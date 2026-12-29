using AdminKit.Auth;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Cli;

/// <summary>
/// The account commands: <c>create-superadmin</c>, <c>setup-token</c>, <c>unlock</c>,
/// <c>reset-mfa</c> and <c>reset-password</c>. Each change and its audit entry run in one unit of
/// work, with the actor <c>system:cli</c>.
/// </summary>
internal sealed class AdminAccountCommands(
    IAdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminPasswordHasher passwordHasher,
    IAdminSecurityStamp securityStamp,
    IAdminSuperAdminRole superAdminRole,
    IAdminAuthAuditHook audit,
    IOptions<AdminKitOptions> options,
    TimeProvider time)
{
    public const string SuperAdminPasswordVariable = "ADMINKIT_SUPERADMIN_PASSWORD";
    public const string ResetPasswordVariable = "ADMINKIT_RESET_PASSWORD";

    private static readonly AdminActor Cli = AdminActor.System("cli");

    public async Task<int> CreateSuperAdminAsync(CreateSuperAdminCommand command, CliInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        const string name = "admin-kit create-superadmin";
        var email = command.Email.Trim();
        if (!AdminEmail.IsValid(email))
        {
            await error.WriteLineAsync($"{name}: --email is not a valid email address.").ConfigureAwait(false);
            return AdminKitCommandRunner.UsageError;
        }

        var displayName = string.IsNullOrWhiteSpace(command.DisplayName) ? email : command.DisplayName.Trim();
        if (await ReadPasswordAsync(name, SuperAdminPasswordVariable, input, error, email, displayName).ConfigureAwait(false) is not { } password)
        {
            return AdminKitCommandRunner.Failure;
        }

        var hash = passwordHasher.Hash(password);
        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        bool created;
        try
        {
            created = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                    await using (context.ConfigureAwait(false))
                    {
                        var normalized = AdminEmail.Normalize(email);
                        if (await context.Admins.AnyAsync(a => a.NormalizedEmail == normalized, ct).ConfigureAwait(false))
                        {
                            return false;
                        }

                        context.Admins.Add(new AdminAccount
                        {
                            Id = id,
                            Email = email,
                            NormalizedEmail = normalized,
                            DisplayName = displayName,
                            PasswordHash = hash,
                            PasswordChangedAt = now,
                            SecurityStamp = AdminSecrets.CreateSecurityStamp(),
                            TokenStamp = AdminSecrets.CreateSecurityStamp(),
                            IsActive = true,
                            CreatedAt = now,
                            CreatedBy = Cli.Id,
                        });
                        await context.SaveChangesAsync(ct).ConfigureAwait(false);
                    }

                    await superAdminRole.AssignAsync(id, Cli.Id, ct).ConfigureAwait(false);
                    await AuditAsync("admins.create", id, "source=cli", ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            created = false;
        }

        if (!created)
        {
            await error.WriteLineAsync($"{name}: an admin with this email exists. Use reset-password or unlock for it.").ConfigureAwait(false);
            return AdminKitCommandRunner.Failure;
        }

        await output.WriteLineAsync($"{name}: SuperAdmin '{email}' is created. Sign in to enroll MFA.").ConfigureAwait(false);
        return AdminKitCommandRunner.Success;
    }

    public async Task<int> CreateSetupTokenAsync(SetupTokenCommand command, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var (token, hash) = AdminSecrets.CreateToken();
        var now = time.GetUtcNow();
        var expiresAt = now + command.Expires;
        var created = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await superAdminRole.AnyActiveAsync(ct).ConfigureAwait(false))
                {
                    return false;
                }

                var id = Guid.CreateVersion7(now);
                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    await context.Tokens
                        .Where(t => t.Purpose == AdminToken.SetupPurpose && t.UsedAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct).ConfigureAwait(false);
                    context.Tokens.Add(new AdminToken
                    {
                        Id = id,
                        Purpose = AdminToken.SetupPurpose,
                        TokenHash = hash,
                        CreatedAt = now,
                        CreatedBy = Cli.Id,
                        ExpiresAt = expiresAt,
                    });
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                await audit.WriteAsync(
                    new AdminAuthAuditEntry("setup.token.create", AdminAuthAuditEntry.Succeeded, Cli, "token", id.ToString()), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

        if (!created)
        {
            await error.WriteLineAsync("admin-kit setup-token: an active SuperAdmin exists. Sign in as that admin, or use create-superadmin, unlock, reset-mfa or reset-password.").ConfigureAwait(false);
            return AdminKitCommandRunner.Failure;
        }

        // Standard output only: the token is never logged.
        await output.WriteLineAsync($"Setup token (valid until {expiresAt:yyyy-MM-dd HH:mm} UTC, one use; earlier setup tokens no longer work):").ConfigureAwait(false);
        await output.WriteLineAsync(token).ConfigureAwait(false);
        await output.WriteLineAsync("Open the setup page under the admin path, for example https://example.com/admin/setup, and enter the token.").ConfigureAwait(false);
        return AdminKitCommandRunner.Success;
    }

    public Task<int> UnlockAsync(UnlockCommand command, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        ChangeAdminAsync(
            "admin-kit unlock",
            command.Email,
            error,
            async (context, admin, ct) =>
            {
                await context.Admins.Where(a => a.Id == admin.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null).SetProperty(a => a.Version, a => a.Version + 1),
                    ct).ConfigureAwait(false);
                await AuditAsync("admins.unlock", admin.Id, null, ct).ConfigureAwait(false);
                await output.WriteLineAsync($"admin-kit unlock: '{admin.Email}' is unlocked.").ConfigureAwait(false);
            },
            cancellationToken);

    public Task<int> ResetMfaAsync(ResetMfaCommand command, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        ChangeAdminAsync(
            "admin-kit reset-mfa",
            command.Email,
            error,
            async (context, admin, ct) =>
            {
                await context.RecoveryCodes.Where(r => r.AdminId == admin.Id).ExecuteDeleteAsync(ct).ConfigureAwait(false);
                await context.Admins.Where(a => a.Id == admin.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.TotpSecret, (byte[]?)null)
                        .SetProperty(a => a.TotpPendingSecret, (byte[]?)null)
                        .SetProperty(a => a.TotpLastTimeStep, (long?)null)
                        .SetProperty(a => a.MfaEnabled, false)
                        .SetProperty(a => a.Version, a => a.Version + 1),
                    ct).ConfigureAwait(false);
                await securityStamp.RenewAsync(admin.Id, ct).ConfigureAwait(false);
                await AuditAsync("admins.mfa.reset", admin.Id, null, ct).ConfigureAwait(false);
                await output.WriteLineAsync($"admin-kit reset-mfa: MFA of '{admin.Email}' is removed and its sessions end. The next sign-in enrolls a new authenticator.").ConfigureAwait(false);
            },
            cancellationToken);

    public async Task<int> ResetPasswordAsync(ResetPasswordCommand command, CliInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        const string name = "admin-kit reset-password";
        var admin = await FindAsync(command.Email, cancellationToken).ConfigureAwait(false);
        if (admin is null)
        {
            await error.WriteLineAsync($"{name}: no admin has this email.").ConfigureAwait(false);
            return AdminKitCommandRunner.Failure;
        }

        if (await ReadPasswordAsync(name, ResetPasswordVariable, input, error, admin.Email, admin.DisplayName).ConfigureAwait(false) is not { } password)
        {
            return AdminKitCommandRunner.Failure;
        }

        var hash = passwordHasher.Hash(password);
        var now = time.GetUtcNow();
        return await ChangeAdminAsync(
            name,
            command.Email,
            error,
            async (context, target, ct) =>
            {
                await context.Admins.Where(a => a.Id == target.Id).ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.PasswordHash, hash)
                        .SetProperty(a => a.PasswordChangedAt, now)
                        .SetProperty(a => a.AccessFailedCount, 0)
                        .SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                        .SetProperty(a => a.Version, a => a.Version + 1),
                    ct).ConfigureAwait(false);
                await securityStamp.RenewAsync(target.Id, ct).ConfigureAwait(false);
                await AuditAsync("admins.password.reset", target.Id, null, ct).ConfigureAwait(false);
                await output.WriteLineAsync($"admin-kit reset-password: the password of '{target.Email}' is set, its lockout is cleared and its sessions end.").ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> ReadPasswordAsync(string name, string variable, CliInput input, TextWriter error, string email, string displayName)
    {
        var (password, readError) = input.ReadNewPassword(variable, error);
        if (password is null)
        {
            await error.WriteLineAsync($"{name}: {readError}").ConfigureAwait(false);
            return null;
        }

        if (AdminPasswordPolicy.Validate(password, options.Value.Password.MinLength, email, displayName) is { } policyError)
        {
            await error.WriteLineAsync($"{name}: {policyError}").ConfigureAwait(false);
            return null;
        }

        return password;
    }

    private async Task<AdminAccount?> FindAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = AdminEmail.Normalize(email);
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await context.Admins.AsNoTracking().SingleOrDefaultAsync(a => a.NormalizedEmail == normalized, cancellationToken).ConfigureAwait(false);
        }
    }

    // Finds the admin inside the unit and runs the change; exit code 1 when no admin has the email.
    private async Task<int> ChangeAdminAsync(
        string name,
        string email,
        TextWriter error,
        Func<AdminKitDbContext, AdminAccount, CancellationToken, Task> change,
        CancellationToken cancellationToken)
    {
        var found = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await FindAsync(email, ct).ConfigureAwait(false) is not { } admin)
                {
                    return false;
                }

                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    await change(context, admin, ct).ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);

        if (!found)
        {
            await error.WriteLineAsync($"{name}: no admin has this email.").ConfigureAwait(false);
            return AdminKitCommandRunner.Failure;
        }

        return AdminKitCommandRunner.Success;
    }

    private Task AuditAsync(string action, Guid adminId, string? reason, CancellationToken cancellationToken) =>
        audit.WriteAsync(new AdminAuthAuditEntry(action, AdminAuthAuditEntry.Succeeded, Cli, "admin", adminId.ToString(), reason), cancellationToken);
}
