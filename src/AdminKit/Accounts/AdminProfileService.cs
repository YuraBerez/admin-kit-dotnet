using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using AdminKit.Actors;
using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Accounts;

/// <summary>The own account on the profile page.</summary>
internal sealed record AdminProfile(Guid Id, string Email, string DisplayName, bool MfaEnabled, int RecoveryCodesLeft);

/// <summary>The outcome of a profile form.</summary>
internal enum AdminProfileOutcome
{
    Succeeded = 0,

    /// <summary>The current password is not correct (or the account is locked).</summary>
    WrongPassword = 1,

    /// <summary>The code is not correct (or the account is locked).</summary>
    WrongCode = 2,

    /// <summary>The TOTP time step was already accepted: wait for a new code.</summary>
    Replay = 3,

    /// <summary>The new password breaks a rule (<see cref="AdminProfileResult.Problem"/>).</summary>
    PasswordProblem = 4,

    DisplayNameInvalid = 5,

    /// <summary>The re-enrollment step is not valid any more (expired, or the account changed): start again.</summary>
    StepExpired = 6,

    /// <summary>The action needs MFA on the account.</summary>
    NoMfa = 7,

    /// <summary>
    /// The session was revoked (another session signed out everywhere, a password or MFA reset,
    /// deactivate) before its next stamp check: nothing changed, the session is signed out.
    /// </summary>
    SessionEnded = 8,
}

/// <summary>The result of a profile form. <see cref="RecoveryCodes"/> are shown once; <see cref="Ticket"/> carries a verified re-enrollment to its confirm.</summary>
internal sealed record AdminProfileResult(AdminProfileOutcome Outcome, AdminPasswordProblem? Problem = null, IReadOnlyList<string>? RecoveryCodes = null, string? Ticket = null)
{
    public static AdminProfileResult Of(AdminProfileOutcome outcome) => new(outcome);
}

/// <summary>
/// The own account of the signed-in admin (static SSR profile pages). A check of the current
/// password or code reserves an attempt (the lockout applies). A change that renews the security
/// stamp signs the current session in again with the new stamp and the same <c>auth_time</c>, so
/// only the other sessions end.
/// </summary>
internal sealed class AdminProfileService(
    AdminCredentialService credentials,
    AdminEnrollmentService enrollment,
    AdminSignInService signIn,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminSecurityStamp stamps,
    IAdminAuditLog audit,
    IAdminPasswordHasher passwordHasher,
    AdminActorNameCache actorNames,
    IDataProtectionProvider dataProtection,
    IOptions<AdminKitOptions> options,
    TimeProvider time)
{
    public const string ReenrollPurpose = "AdminKit.Reenroll.v1";

    /// <summary>How long a verified re-enrollment waits for its confirm.</summary>
    public static readonly TimeSpan ReenrollLifetime = TimeSpan.FromMinutes(10);

    private readonly IDataProtector _ticketProtector = dataProtection.CreateProtector(ReenrollPurpose);

    /// <summary>The own account, or null when the row is gone (a deleted admin until the next stamp check ends the session).</summary>
    public async Task<AdminProfile?> FindAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var adminId = AdminIdOf(http);
        return await QueryAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == adminId)
                .Select(a => new AdminProfile(a.Id, a.Email, a.DisplayName, a.MfaEnabled, c.RecoveryCodes.Count(r => r.AdminId == a.Id && r.UsedAt == null)))
                .SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<AdminProfile> GetAsync(HttpContext http, CancellationToken cancellationToken) =>
        await FindAsync(http, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The signed-in admin does not exist.");

    public async Task<AdminProfileResult> ChangeDisplayNameAsync(HttpContext http, string? displayName, CancellationToken cancellationToken)
    {
        var adminId = AdminIdOf(http);
        if (!AdminLinkService.IsValidDisplayName(displayName))
        {
            return AdminProfileResult.Of(AdminProfileOutcome.DisplayNameInvalid);
        }

        var name = displayName!.Trim();
        return await ChangeAndRefreshAsync(http, "admins.display_name.change", renewStamp: false, mfa: null, (c, ct) =>
            c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(s => s.SetProperty(a => a.DisplayName, name).SetProperty(a => a.Version, a => a.Version + 1), ct),
            null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the current password, sets the new one and ends the other sessions.</summary>
    public async Task<AdminProfileResult> ChangePasswordAsync(HttpContext http, string? currentPassword, string? newPassword, CancellationToken cancellationToken)
    {
        var profile = await GetAsync(http, cancellationToken).ConfigureAwait(false);
        if (AdminPasswordPolicy.Check(newPassword, options.Value.Password.MinLength, profile.Email, profile.DisplayName) is { } problem)
        {
            return new AdminProfileResult(AdminProfileOutcome.PasswordProblem, problem);
        }

        if (!await CheckPasswordAsync(profile, currentPassword, cancellationToken).ConfigureAwait(false))
        {
            return AdminProfileResult.Of(AdminProfileOutcome.WrongPassword);
        }

        var hash = passwordHasher.Hash(newPassword!);
        var now = time.GetUtcNow();
        return await ChangeAndRefreshAsync(http, "admins.password.change", renewStamp: true, mfa: null, (c, ct) =>
            c.Admins.Where(a => a.Id == profile.Id).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.PasswordHash, hash)
                    .SetProperty(a => a.PasswordChangedAt, now)
                    .SetProperty(a => a.AccessFailedCount, 0)
                    .SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                    .SetProperty(a => a.Version, a => a.Version + 1),
                ct),
            null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Step 1 of the (re-)enrollment: the current password and, when MFA is on, a current code.
    /// Then a new pending secret (the live one stays until the confirm) and a ticket for step 2,
    /// bound to the admin and the current stamp, valid for <see cref="ReenrollLifetime"/>.
    /// </summary>
    public async Task<AdminProfileResult> StartReenrollAsync(HttpContext http, string? password, string? code, CancellationToken cancellationToken)
    {
        var profile = await GetAsync(http, cancellationToken).ConfigureAwait(false);
        if (await EndIfRevokedAsync(http, cancellationToken).ConfigureAwait(false) is { } ended)
        {
            return ended;
        }

        if (!await CheckPasswordAsync(profile, password, cancellationToken).ConfigureAwait(false))
        {
            return AdminProfileResult.Of(AdminProfileOutcome.WrongPassword);
        }

        if (profile.MfaEnabled && await CheckCodeAsync(profile.Id, code, cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return AdminProfileResult.Of(failed);
        }

        CryptographicOperations.ZeroMemory(await enrollment.RestartPendingSecretAsync(profile.Id, cancellationToken).ConfigureAwait(false));

        // The ticket carries the stamp of this session, which the check above found current.
        var stamp = AdminSignInService.SessionStamp(http)!;
        var ticket = new ReenrollTicket(profile.Id, stamp, (time.GetUtcNow() + ReenrollLifetime).ToUnixTimeSeconds());
        return new AdminProfileResult(AdminProfileOutcome.Succeeded, Ticket: Base64Url.EncodeToString(_ticketProtector.Protect(JsonSerializer.SerializeToUtf8Bytes(ticket))));
    }

    /// <summary>The pending secret of a valid re-enrollment ticket, or null (start again).</summary>
    public async Task<EnrollmentStart?> ReadReenrollAsync(HttpContext http, string? ticket, CancellationToken cancellationToken)
    {
        if (!await IsValidTicketAsync(http, ticket, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var profile = await GetAsync(http, cancellationToken).ConfigureAwait(false);
        var secret = await enrollment.GetOrCreatePendingSecretAsync(profile.Id, cancellationToken).ConfigureAwait(false);
        try
        {
            return AdminEnrollmentService.Start(options.Value.TotpIssuer ?? string.Empty, profile.Email, secret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>Step 2: the first code of the new secret. The new secret becomes live, new recovery codes, other sessions end.</summary>
    public async Task<AdminProfileResult> ConfirmReenrollAsync(HttpContext http, string? ticket, string? code, CancellationToken cancellationToken)
    {
        if (!await IsValidTicketAsync(http, ticket, cancellationToken).ConfigureAwait(false))
        {
            return await EndIfRevokedAsync(http, cancellationToken).ConfigureAwait(false) ?? AdminProfileResult.Of(AdminProfileOutcome.StepExpired);
        }

        // The write needs the stamp of this session: a revocation after the ticket check wins.
        var result = await enrollment.ConfirmAsync(AdminIdOf(http), code ?? string.Empty, null, cancellationToken, AdminSignInService.SessionStamp(http)).ConfigureAwait(false);
        return result.Outcome switch
        {
            CredentialOutcome.Succeeded => await RefreshWithCodesAsync(http, result.SecurityStamp!, result.RecoveryCodes!, cancellationToken).ConfigureAwait(false),
            CredentialOutcome.Replay => await EndIfRevokedAsync(http, cancellationToken).ConfigureAwait(false) ?? AdminProfileResult.Of(AdminProfileOutcome.StepExpired),
            _ => AdminProfileResult.Of(AdminProfileOutcome.WrongCode),
        };
    }

    /// <summary>A new recovery code set (the old codes stop working) after a current code; other sessions end.</summary>
    public async Task<AdminProfileResult> RegenerateRecoveryCodesAsync(HttpContext http, string? code, CancellationToken cancellationToken)
    {
        var profile = await GetAsync(http, cancellationToken).ConfigureAwait(false);
        if (!profile.MfaEnabled)
        {
            return AdminProfileResult.Of(AdminProfileOutcome.NoMfa);
        }

        if (await CheckCodeAsync(profile.Id, code, cancellationToken).ConfigureAwait(false) is { } failed)
        {
            return AdminProfileResult.Of(failed);
        }

        var codes = AdminEnrollmentService.NewRecoveryCodes();
        var now = time.GetUtcNow();
        return await ChangeAndRefreshAsync(http, "admins.mfa.recovery_codes", renewStamp: true, mfa: true, async (c, ct) =>
        {
            await AdminEnrollmentService.ReplaceRecoveryCodesAsync(c, profile.Id, codes, now, ct).ConfigureAwait(false);
            return 1;
        }, codes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends every other session of the admin; this session stays signed in.</summary>
    public Task<AdminProfileResult> SignOutOtherSessionsAsync(HttpContext http, CancellationToken cancellationToken) =>
        ChangeAndRefreshAsync(http, "admins.sign_out_everywhere", renewStamp: true, mfa: null, (_, _) => Task.FromResult(1), null, cancellationToken);

    private async Task<AdminProfileResult> RefreshWithCodesAsync(HttpContext http, string stamp, IReadOnlyList<string> codes, CancellationToken cancellationToken) =>
        await signIn.RefreshAsync(http, mfa: true, stamp, cancellationToken).ConfigureAwait(false)
            ? new AdminProfileResult(AdminProfileOutcome.Succeeded, RecoveryCodes: codes)
            : AdminProfileResult.Of(AdminProfileOutcome.SessionEnded);

    // One read: the session's stamp claim is the stored stamp and the admin is active. Else the
    // session ends and SessionEnded comes back; null when the session is current.
    private async Task<AdminProfileResult?> EndIfRevokedAsync(HttpContext http, CancellationToken cancellationToken)
    {
        var adminId = AdminIdOf(http);
        var row = await QueryAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => new { a.SecurityStamp, a.IsActive }).SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (row is { IsActive: true } && AdminSignInService.SameStamp(row.SecurityStamp, AdminSignInService.SessionStamp(http)))
        {
            return null;
        }

        await signIn.EndRevokedSessionAsync(http, row is null ? "deleted" : !row.IsActive ? "inactive" : "stamp", cancellationToken).ConfigureAwait(false);
        return AdminProfileResult.Of(AdminProfileOutcome.SessionEnded);
    }

    private async Task<bool> CheckPasswordAsync(AdminProfile profile, string? password, CancellationToken cancellationToken)
    {
        var result = await credentials.CheckPasswordAsync(profile.Email, password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return result.Outcome == CredentialOutcome.Succeeded && result.AdminId == profile.Id;
    }

    // Null when the code is accepted; else the outcome to show.
    private async Task<AdminProfileOutcome?> CheckCodeAsync(Guid adminId, string? code, CancellationToken cancellationToken)
    {
        var result = await credentials.CheckTotpAsync(adminId, code ?? string.Empty, null, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            CredentialOutcome.Succeeded => null,
            CredentialOutcome.Replay => AdminProfileOutcome.Replay,
            _ => AdminProfileOutcome.WrongCode,
        };
    }

    private async Task<bool> IsValidTicketAsync(HttpContext http, string? value, CancellationToken cancellationToken)
    {
        ReenrollTicket? ticket;
        try
        {
            ticket = string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<ReenrollTicket>(_ticketProtector.Unprotect(Base64Url.DecodeFromChars(value)));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            ticket = null;
        }

        if (ticket is null || ticket.AdminId != AdminIdOf(http) || ticket.Expires < time.GetUtcNow().ToUnixTimeSeconds()
            || !AdminSignInService.SameStamp(ticket.Stamp, AdminSignInService.SessionStamp(http)))
        {
            return false;
        }

        // A changed stamp (a confirm, a password change, a sign-out everywhere) ends the ticket.
        var stamp = await StampAsync(ticket.AdminId, cancellationToken).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(stamp), System.Text.Encoding.UTF8.GetBytes(ticket.Stamp));
    }

    private Task<string> StampAsync(Guid adminId, CancellationToken cancellationToken) =>
        QueryAsync(c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.SecurityStamp).SingleAsync(cancellationToken), cancellationToken);

    // The change of the own account and the new cookie. In one unit: the admin row is locked
    // (FOR UPDATE), the session's stamp must be the stored one and the admin active (else nothing is
    // written and the session ends), then the write, the stamp renewal and the audit entry. The new
    // cookie carries the stamp that this unit left on the row.
    private async Task<AdminProfileResult> ChangeAndRefreshAsync(
        HttpContext http,
        string action,
        bool renewStamp,
        bool? mfa,
        Func<AdminKitDbContext, CancellationToken, Task<int>> write,
        IReadOnlyList<string>? codes,
        CancellationToken cancellationToken)
    {
        var adminId = AdminIdOf(http);
        var sessionStamp = AdminSignInService.SessionStamp(http);
        var (stamp, revoked) = await unitOfWork.ExecuteAsync<(string? Stamp, string? Revoked)>(async ct =>
        {
            var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (context.ConfigureAwait(false))
            {
                var row = (await context.Dialect.ForUpdate<AdminAccount>(context, (nameof(AdminAccount.Id), adminId)).AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                if (row is null || !row.IsActive || !AdminSignInService.SameStamp(row.SecurityStamp, sessionStamp))
                {
                    return (null, row is null ? "deleted" : !row.IsActive ? "inactive" : "stamp");
                }

                await write(context, ct).ConfigureAwait(false);
                actorNames.EvictAfterCommit(unitOfWork, adminId);
                if (!renewStamp)
                {
                    await audit.WriteAsync(new AdminAuditEntry(action, "admin", adminId.ToString()), ct).ConfigureAwait(false);
                    return (row.SecurityStamp, null);
                }

                await stamps.RenewAsync(adminId, ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuditEntry(action, "admin", adminId.ToString()), ct).ConfigureAwait(false);
                return (await context.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.SecurityStamp).SingleAsync(ct).ConfigureAwait(false), null);
            }
        }, cancellationToken).ConfigureAwait(false);

        if (revoked is not null)
        {
            await signIn.EndRevokedSessionAsync(http, revoked, cancellationToken).ConfigureAwait(false);
            return AdminProfileResult.Of(AdminProfileOutcome.SessionEnded);
        }

        return await signIn.RefreshAsync(http, mfa, stamp, cancellationToken).ConfigureAwait(false)
            ? new AdminProfileResult(AdminProfileOutcome.Succeeded, RecoveryCodes: codes)
            : AdminProfileResult.Of(AdminProfileOutcome.SessionEnded);
    }

    private static Guid AdminIdOf(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return AdminClaims.GetAdminId(http.User) ?? throw new InvalidOperationException("No admin is signed in.");
    }

    private async Task<T> QueryAsync<T>(Func<AdminKitDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await work(context).ConfigureAwait(false);
        }
    }

    private sealed record ReenrollTicket(Guid AdminId, string Stamp, long Expires);
}
