using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Accounts;

/// <summary>The outcome of a link form (invitation, password reset, setup).</summary>
internal enum AdminLinkOutcome
{
    Succeeded = 0,

    /// <summary>The token is not valid: unknown, expired, used, revoked, or the invitation no longer holds. One uniform message.</summary>
    Invalid = 1,

    /// <summary>The new password breaks a rule (<see cref="AdminLinkResult.Problem"/>). Nothing was used up.</summary>
    PasswordProblem = 2,

    /// <summary>The display name is empty or too long.</summary>
    DisplayNameInvalid = 3,

    /// <summary>Setup: the email is not a valid address.</summary>
    EmailInvalid = 4,

    /// <summary>Setup: an admin with the email exists.</summary>
    EmailTaken = 5,

    /// <summary>Setup: an active SuperAdmin exists (the page answers 404).</summary>
    NotAvailable = 6,
}

/// <summary>The result of a link form. <see cref="AdminId"/> is set on success.</summary>
internal sealed record AdminLinkResult(AdminLinkOutcome Outcome, Guid? AdminId = null, AdminPasswordProblem? Problem = null);

/// <summary>
/// The anonymous one-time link flows: invitation accept, password reset by another admin's link,
/// and the first SuperAdmin through a setup token. Tokens are looked up by their SHA-256 (unique
/// index); a token that is not valid for any reason gives one uniform outcome. A write takes the
/// token row with <c>FOR UPDATE</c> and uses it up in the same unit as the change, so a parallel
/// second use waits and then fails.
/// </summary>
internal sealed class AdminLinkService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminRoleAssignmentService assignments,
    IAdminSuperAdminRole superAdminRole,
    IAdminPasswordHasher passwordHasher,
    IAdminSecurityStamp stamps,
    IAdminAuthAuditHook audit,
    AdminPermissionCache cache,
    IOptions<AdminKitOptions> options,
    TimeProvider time)
{
    /// <summary>The maximum length of a display name.</summary>
    public const int DisplayNameMaxLength = 100;

    private static readonly AdminActor Setup = AdminActor.System("setup");

    /// <summary>True when <paramref name="displayName"/> (trimmed) is not empty and at most <see cref="DisplayNameMaxLength"/> characters.</summary>
    public static bool IsValidDisplayName(string? displayName) =>
        !string.IsNullOrWhiteSpace(displayName) && displayName.Trim().Length <= DisplayNameMaxLength;

    /// <summary>The email of a valid invitation (no write), or null.</summary>
    public async Task<string?> FindInvitationAsync(string? token, CancellationToken cancellationToken)
    {
        if (HashOf(token) is not { } hash)
        {
            return null;
        }

        var now = time.GetUtcNow();
        return await QueryAsync(
            c => c.Invitations.AsNoTracking()
                .Where(i => i.TokenHash == hash && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
                .Select(i => i.Email).SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Accepts an invitation: the invitation is valid, the inviter is active and may still give
    /// every role, no admin has the email; then the admin is created with the roles.
    /// </summary>
    public async Task<AdminLinkResult> AcceptInvitationAsync(string? token, string? displayName, string? password, CancellationToken cancellationToken)
    {
        if (HashOf(token) is not { } hash)
        {
            return new AdminLinkResult(AdminLinkOutcome.Invalid);
        }

        var now = time.GetUtcNow();
        Guid? invitationId = null;
        string? failure = null;
        try
        {
            return await unitOfWork.ExecuteAsync(async ct =>
            {
                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    var invitation = (await context.Invitations
                        .FromSql($"SELECT * FROM admin.admin_invitations WHERE token_hash = {hash} FOR UPDATE")
                        .ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                    if (invitation is null)
                    {
                        return new AdminLinkResult(AdminLinkOutcome.Invalid);
                    }

                    invitationId = invitation.Id;
                    failure = invitation.AcceptedAt is not null ? "accepted"
                        : invitation.RevokedAt is not null ? "revoked"
                        : invitation.ExpiresAt <= now ? "expired"
                        : invitation.CreatedBy is null ? "inviter"
                        : null;
                    if (failure is not null)
                    {
                        return new AdminLinkResult(AdminLinkOutcome.Invalid);
                    }

                    // The inviter is checked again now: active, admins.manage, may still give every role.
                    failure = "inviter";
                    await assignments.EnsureInviterCanAssignAsync(invitation.CreatedBy!.Value, invitation.RoleIds.ToHashSet(), ct).ConfigureAwait(false);
                    failure = null;

                    if (await context.Admins.AnyAsync(a => a.NormalizedEmail == invitation.NormalizedEmail, ct).ConfigureAwait(false))
                    {
                        failure = "email_taken";
                        return new AdminLinkResult(AdminLinkOutcome.Invalid);
                    }

                    if (!IsValidDisplayName(displayName))
                    {
                        return new AdminLinkResult(AdminLinkOutcome.DisplayNameInvalid);
                    }

                    var name = displayName!.Trim();
                    if (AdminPasswordPolicy.Check(password, options.Value.Password.MinLength, invitation.Email, name) is { } problem)
                    {
                        return new AdminLinkResult(AdminLinkOutcome.PasswordProblem, Problem: problem);
                    }

                    var adminId = Guid.CreateVersion7(now);
                    var inviter = invitation.CreatedBy.Value.ToString();
                    context.Admins.Add(NewAdmin(adminId, invitation.Email, name, passwordHasher.Hash(password!), now, inviter));
                    context.RoleAssignments.AddRange(invitation.RoleIds.Select(r => new AdminRoleAssignment { AdminId = adminId, RoleId = r, AssignedAt = now, AssignedBy = inviter }));
                    invitation.AcceptedAt = now;
                    invitation.AcceptedAdminId = adminId;
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);

                    var actor = await AdminAuditActors.AdminAsync(context, adminId, ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("admins.invite.accept", AdminAuthAuditEntry.Succeeded, actor, "invitation", invitation.Id.ToString()), ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("admins.create", AdminAuthAuditEntry.Succeeded, actor, "admin", adminId.ToString(), $"source=invite inviter={inviter}"), ct).ConfigureAwait(false);
                    cache.InvalidateAfterCommit(unitOfWork);
                    return new AdminLinkResult(AdminLinkOutcome.Succeeded, adminId);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AdminForbiddenException)
        {
            // The inviter lost the right to give a role, or was deactivated or deleted.
            return new AdminLinkResult(AdminLinkOutcome.Invalid);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
        {
            // An admin with the email was created, or a role was deleted, at the same time.
            failure = "conflict";
            return new AdminLinkResult(AdminLinkOutcome.Invalid);
        }
        finally
        {
            if (failure is not null && invitationId is { } id)
            {
                await AuditFailureAsync("admins.invite.accept", "invitation", id, failure, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The email of the admin of a valid password reset token (no write), or null.</summary>
    public async Task<string?> FindPasswordResetAsync(string? token, CancellationToken cancellationToken)
    {
        if (HashOf(token) is not { } hash)
        {
            return null;
        }

        var now = time.GetUtcNow();
        return await QueryAsync(
            c => c.Tokens.AsNoTracking()
                .Where(t => t.TokenHash == hash && t.Purpose == AdminToken.PasswordResetPurpose && t.UsedAt == null && t.ExpiresAt > now)
                .Join(c.Admins, t => t.AdminId, a => (Guid?)a.Id, (t, a) => a.Email)
                .SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the new password with a reset token: the token is used up, the lockout is cleared and
    /// every session of the admin ends. MFA stays.
    /// </summary>
    public async Task<AdminLinkResult> ResetPasswordAsync(string? token, string? password, CancellationToken cancellationToken)
    {
        if (HashOf(token) is not { } hash)
        {
            return new AdminLinkResult(AdminLinkOutcome.Invalid);
        }

        var now = time.GetUtcNow();
        return await unitOfWork.ExecuteAsync(async ct =>
        {
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var row = (await context.Tokens
                    .FromSql($"SELECT * FROM admin.admin_tokens WHERE token_hash = {hash} AND purpose = {AdminToken.PasswordResetPurpose} FOR UPDATE")
                    .ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                var admin = row is { UsedAt: null, AdminId: { } adminId } && row.ExpiresAt > now
                    ? await context.Admins.SingleOrDefaultAsync(a => a.Id == adminId, ct).ConfigureAwait(false)
                    : null;
                if (row is null || admin is null)
                {
                    return new AdminLinkResult(AdminLinkOutcome.Invalid);
                }

                if (AdminPasswordPolicy.Check(password, options.Value.Password.MinLength, admin.Email, admin.DisplayName) is { } problem)
                {
                    return new AdminLinkResult(AdminLinkOutcome.PasswordProblem, Problem: problem);
                }

                row.UsedAt = now;
                admin.PasswordHash = passwordHasher.Hash(password!);
                admin.PasswordChangedAt = now;
                admin.AccessFailedCount = 0;
                admin.LockoutEnd = null;
                admin.Version++;
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
                await stamps.RenewAsync(admin.Id, ct).ConfigureAwait(false);
                var actor = await AdminAuditActors.AdminAsync(context, admin.Id, ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuthAuditEntry("admins.password.reset", AdminAuthAuditEntry.Succeeded, actor, "admin", admin.Id.ToString(), "source=link"), ct).ConfigureAwait(false);
                return new AdminLinkResult(AdminLinkOutcome.Succeeded, admin.Id);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True while no active admin has the SuperAdmin role: only then <c>/setup</c> exists.</summary>
    public async Task<bool> IsSetupAvailableAsync(CancellationToken cancellationToken) =>
        !await unitOfWork.ExecuteAsync(superAdminRole.AnyActiveAsync, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates the first SuperAdmin with a setup token. In one unit: the SuperAdmin role row lock,
    /// no active SuperAdmin, the token valid and used up, the admin created with the role.
    /// </summary>
    public async Task<AdminLinkResult> CompleteSetupAsync(string? token, string? email, string? displayName, string? password, CancellationToken cancellationToken)
    {
        var address = email?.Trim() ?? string.Empty;
        var name = displayName?.Trim() ?? string.Empty;
        if (HashOf(token) is not { } hash)
        {
            return new AdminLinkResult(AdminLinkOutcome.Invalid);
        }

        if (!AdminEmail.IsValid(address))
        {
            return new AdminLinkResult(AdminLinkOutcome.EmailInvalid);
        }

        if (!IsValidDisplayName(name))
        {
            return new AdminLinkResult(AdminLinkOutcome.DisplayNameInvalid);
        }

        if (AdminPasswordPolicy.Check(password, options.Value.Password.MinLength, address, name) is { } problem)
        {
            return new AdminLinkResult(AdminLinkOutcome.PasswordProblem, Problem: problem);
        }

        var now = time.GetUtcNow();
        var passwordHash = passwordHasher.Hash(password!);
        try
        {
            return await unitOfWork.ExecuteAsync(async ct =>
            {
                await superAdminRole.LockAsync(ct).ConfigureAwait(false);
                if (await superAdminRole.AnyActiveAsync(ct).ConfigureAwait(false))
                {
                    return new AdminLinkResult(AdminLinkOutcome.NotAvailable);
                }

                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    var row = (await context.Tokens
                        .FromSql($"SELECT * FROM admin.admin_tokens WHERE token_hash = {hash} AND purpose = {AdminToken.SetupPurpose} FOR UPDATE")
                        .ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                    if (row is null || row.UsedAt is not null || row.ExpiresAt <= now)
                    {
                        return new AdminLinkResult(AdminLinkOutcome.Invalid);
                    }

                    var normalized = AdminEmail.Normalize(address);
                    if (await context.Admins.AnyAsync(a => a.NormalizedEmail == normalized, ct).ConfigureAwait(false))
                    {
                        return new AdminLinkResult(AdminLinkOutcome.EmailTaken);
                    }

                    var adminId = Guid.CreateVersion7(now);
                    context.Admins.Add(NewAdmin(adminId, address, name, passwordHash, now, Setup.Id));
                    row.UsedAt = now;
                    await context.SaveChangesAsync(ct).ConfigureAwait(false);
                    await superAdminRole.AssignAsync(adminId, Setup.Id, ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("admins.create", AdminAuthAuditEntry.Succeeded, Setup, "admin", adminId.ToString(), "source=setup"), ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("setup.complete", AdminAuthAuditEntry.Succeeded, Setup, "admin", adminId.ToString(), $"token={row.Id}"), ct).ConfigureAwait(false);
                    return new AdminLinkResult(AdminLinkOutcome.Succeeded, adminId);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new AdminLinkResult(AdminLinkOutcome.EmailTaken);
        }
    }

    private static AdminAccount NewAdmin(Guid id, string email, string displayName, string passwordHash, DateTimeOffset now, string createdBy) => new()
    {
        Id = id,
        Email = email,
        NormalizedEmail = AdminEmail.Normalize(email),
        DisplayName = displayName,
        PasswordHash = passwordHash,
        PasswordChangedAt = now,
        SecurityStamp = AdminSecrets.CreateSecurityStamp(),
        IsActive = true,
        CreatedAt = now,
        CreatedBy = createdBy,
    };

    // A token is base64url of 32 bytes (43 characters); other input is never looked up.
    private static byte[]? HashOf(string? token)
    {
        var value = token?.Trim();
        return string.IsNullOrEmpty(value) || value.Length > 128 ? null : AdminSecrets.HashToken(value);
    }

    private Task<bool> AuditFailureAsync(string action, string targetType, Guid targetId, string reason, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await audit.WriteAsync(new AdminAuthAuditEntry(action, AdminAuthAuditEntry.Failed, AdminActor.Anonymous, targetType, targetId.ToString(), reason), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    private async Task<T> QueryAsync<T>(Func<AdminKitDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await work(context).ConfigureAwait(false);
        }
    }
}
