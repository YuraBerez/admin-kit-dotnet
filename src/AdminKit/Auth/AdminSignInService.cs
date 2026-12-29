using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminKit.Data;
using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Auth;

/// <summary>The steps of a pending sign-in, as stored in the cookie and in <c>pending_sign_in_step</c>.</summary>
internal static class PendingStep
{
    public const string Mfa = "mfa";
    public const string Enroll = "enroll";
}

/// <summary>A valid pending sign-in: the password step passed, an MFA step follows.</summary>
internal sealed record PendingSignIn(Guid AdminId, string Step, string ReturnUrl, byte[] NonceHash);

/// <summary>The result of a sign-in step for the page.</summary>
/// <param name="Outcome">The outcome of the step.</param>
/// <param name="Redirect">Where the browser goes next (an absolute path); null: the page shows <paramref name="Outcome"/>.</param>
/// <param name="RecoveryCodesLeft">After a recovery code sign-in: the unused codes.</param>
/// <param name="RecoveryCodes">After an enrollment: the new recovery codes, shown once.</param>
internal sealed record SignInStepResult(CredentialOutcome Outcome, string? Redirect = null, int? RecoveryCodesLeft = null, IReadOnlyList<string>? RecoveryCodes = null)
{
    public static SignInStepResult Failed(CredentialOutcome outcome = CredentialOutcome.Failed) => new(outcome);
}

/// <summary>
/// The sign-in flows of the static SSR pages. Between the password step and the MFA step the
/// browser holds only the pending cookie (<see cref="PendingCookieName"/>), never the
/// <c>AdminKit</c> cookie. The pending cookie carries a single-use nonce whose SHA-256 is stored on
/// the admin row; the step that completes the sign-in clears it in the same statement as its
/// success write, so a pending cookie completes one sign-in only.
/// </summary>
internal sealed class AdminSignInService(
    AdminCredentialService credentials,
    AdminEnrollmentService enrollment,
    AdminTotpSecretProtector secretProtector,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminAuthAuditHook audit,
    IAdminSecurityStamp securityStamp,
    IAdminSessionRegistry sessions,
    IDataProtectionProvider dataProtection,
    IOptions<AdminKitOptions> options,
    TimeProvider time)
{
    public const string PendingCookieName = "__Secure-AdminKit.Pending";
    public const string PendingPurpose = "AdminKit.PendingSignIn.v1";
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(10);

    private readonly IDataProtector _pendingProtector = dataProtection.CreateProtector(PendingPurpose);

    /// <summary>The admin path base: <c>{host PathBase}{prefix}</c>.</summary>
    public static PathString AdminBase(HttpContext context) => AdminKitBranch.CanonicalPathBase(context);

    /// <summary>The login page with a notice that the sign-in must start again.</summary>
    public static string LoginAgain(HttpContext context) => AdminBase(context) + "/login?signin=again";

    /// <summary>
    /// The password step. Admin with MFA: pending cookie for the TOTP step. No MFA and
    /// <see cref="AdminMfaPolicy.Required"/>: pending cookie for the enrollment. Else the sign-in
    /// completes with <c>amr=pwd</c>.
    /// </summary>
    public async Task<SignInStepResult> PasswordAsync(HttpContext http, string email, string password, string? returnUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var result = await credentials.CheckPasswordAsync(email, password, cancellationToken).ConfigureAwait(false);
        if (result.Outcome != CredentialOutcome.Succeeded || result.AdminId is not { } adminId)
        {
            return SignInStepResult.Failed(result.Outcome);
        }

        var target = AdminReturnUrl.Resolve(returnUrl, AdminBase(http));
        DeletePendingCookie(http);
        if (result.MfaEnabled)
        {
            await StartPendingAsync(http, adminId, result.SecurityStamp!, PendingStep.Mfa, target, cancellationToken).ConfigureAwait(false);
            return new SignInStepResult(CredentialOutcome.Succeeded, AdminBase(http) + "/login/mfa");
        }

        if (options.Value.Mfa == AdminMfaPolicy.Required)
        {
            await StartPendingAsync(http, adminId, result.SecurityStamp!, PendingStep.Enroll, target, cancellationToken).ConfigureAwait(false);
            return new SignInStepResult(CredentialOutcome.Succeeded, AdminBase(http) + "/login/enroll");
        }

        var now = time.GetUtcNow();
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await ExecuteAsync(
                    c => c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                        s => s.SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                            .SetProperty(a => a.LastSignInAt, now)
                            .SetProperty(a => a.PendingSignInHash, (byte[]?)null).SetProperty(a => a.PendingSignInStep, (string?)null),
                        ct),
                    ct).ConfigureAwait(false);
                var actor = await ExecuteAsync(c => AdminAuditActors.AdminAsync(c, adminId, ct), ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuthAuditEntry("auth.sign_in", AdminAuthAuditEntry.Succeeded, actor, "admin", adminId.ToString(), "pwd"), ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        await SignInAsync(http, adminId, mfa: false, cancellationToken).ConfigureAwait(false);
        return new SignInStepResult(CredentialOutcome.Succeeded, target);
    }

    /// <summary>
    /// Reads and checks the pending cookie for <paramref name="step"/>: the cookie is intact and
    /// not expired, its step equals the page step and the stored step, the admin is active, the
    /// stamp is the same and the nonce is the stored one. Else the cookie is deleted and null comes back.
    /// </summary>
    public async Task<PendingSignIn?> ReadPendingAsync(HttpContext http, string step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var payload = ReadPendingCookie(http);
        if (payload is null || payload.Step != step || payload.Expires < time.GetUtcNow().ToUnixTimeSeconds())
        {
            DeletePendingCookie(http);
            return null;
        }

        var row = await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == payload.AdminId)
                .Select(a => new { a.IsActive, a.SecurityStamp, a.PendingSignInHash, a.PendingSignInStep })
                .SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var nonceHash = AdminSecrets.HashToken(payload.Nonce);
        if (row is null || !row.IsActive || row.PendingSignInStep != step || row.PendingSignInHash is null
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(row.SecurityStamp), Encoding.UTF8.GetBytes(payload.Stamp))
            || !CryptographicOperations.FixedTimeEquals(row.PendingSignInHash, nonceHash))
        {
            DeletePendingCookie(http);
            return null;
        }

        return new PendingSignIn(payload.AdminId, step, AdminReturnUrl.Resolve(payload.ReturnUrl, AdminBase(http)), nonceHash);
    }

    /// <summary>The TOTP step of a pending sign-in.</summary>
    public async Task<SignInStepResult> TotpAsync(HttpContext http, PendingSignIn pending, string code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(pending);
        var result = await credentials.CheckTotpAsync(pending.AdminId, code, pending.NonceHash, cancellationToken).ConfigureAwait(false);
        return result.Outcome switch
        {
            CredentialOutcome.Succeeded => await CompleteAsync(http, pending, cancellationToken).ConfigureAwait(false),
            CredentialOutcome.LockedOut or CredentialOutcome.Inactive => EndPending(http, result.Outcome),
            _ => SignInStepResult.Failed(result.Outcome),
        };
    }

    /// <summary>
    /// The recovery code step. When the live TOTP secret cannot be decrypted (Data Protection key
    /// lost), the sign-in does not complete yet: the pending sign-in moves to the enrollment.
    /// </summary>
    public async Task<SignInStepResult> RecoveryCodeAsync(HttpContext http, PendingSignIn pending, string code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(pending);
        var result = await credentials.CheckRecoveryCodeAsync(pending.AdminId, code, pending.NonceHash, cancellationToken).ConfigureAwait(false);
        if (result.Outcome is CredentialOutcome.LockedOut or CredentialOutcome.Inactive)
        {
            return EndPending(http, result.Outcome);
        }

        if (result.Outcome != CredentialOutcome.Succeeded)
        {
            return SignInStepResult.Failed(result.Outcome);
        }

        var admin = await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == pending.AdminId).Select(a => new { a.TotpSecret, a.SecurityStamp }).SingleAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (admin.TotpSecret is null || secretProtector.TryUnprotect(admin.TotpSecret) is not { } secret)
        {
            await StartPendingAsync(http, pending.AdminId, admin.SecurityStamp, PendingStep.Enroll, pending.ReturnUrl, cancellationToken).ConfigureAwait(false);
            return new SignInStepResult(CredentialOutcome.SecretUnreadable, AdminBase(http) + "/login/enroll");
        }

        CryptographicOperations.ZeroMemory(secret);
        await SignInAsync(http, pending.AdminId, mfa: true, cancellationToken).ConfigureAwait(false);
        DeletePendingCookie(http);
        return new SignInStepResult(CredentialOutcome.Succeeded, pending.ReturnUrl, result.RecoveryCodesLeft);
    }

    /// <summary>The secret to show on the enrollment page of a pending sign-in.</summary>
    public async Task<EnrollmentStart> StartEnrollmentAsync(PendingSignIn pending, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var email = await ExecuteAsync(c => c.Admins.AsNoTracking().Where(a => a.Id == pending.AdminId).Select(a => a.Email).SingleAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var secret = await enrollment.GetOrCreatePendingSecretAsync(pending.AdminId, cancellationToken).ConfigureAwait(false);
        try
        {
            return AdminEnrollmentService.Start(options.Value.TotpIssuer ?? string.Empty, email, secret);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>The enrollment confirm: on success the full cookie (<c>amr=pwd mfa</c>) is set on this response.</summary>
    public async Task<SignInStepResult> ConfirmEnrollmentAsync(HttpContext http, PendingSignIn pending, string code, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(pending);
        var result = await enrollment.ConfirmAsync(pending.AdminId, code, pending.NonceHash, cancellationToken).ConfigureAwait(false);
        if (result.Outcome is CredentialOutcome.LockedOut or CredentialOutcome.Inactive or CredentialOutcome.Replay)
        {
            return EndPending(http, result.Outcome);
        }

        if (result.Outcome != CredentialOutcome.Succeeded)
        {
            return SignInStepResult.Failed(result.Outcome);
        }

        await SignInAsync(http, pending.AdminId, mfa: true, cancellationToken).ConfigureAwait(false);
        DeletePendingCookie(http);
        return new SignInStepResult(CredentialOutcome.Succeeded, pending.ReturnUrl, RecoveryCodes: result.RecoveryCodes);
    }

    /// <summary>
    /// Deletes the <c>AdminKit</c> cookie and the pending cookie, and renews the security stamp: every
    /// other session of the admin (other tabs and circuits of this browser, and other devices) ends
    /// at its next stamp check, at most one <see cref="AdminSessionOptions.SecurityStampValidationInterval"/> later.
    /// The token stamp does not change, so the MCP tokens of the admin stay valid (ADR-0024).
    /// </summary>
    public async Task SignOutAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (AdminClaims.GetAdminId(http.User) is { } adminId)
        {
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await securityStamp.RenewSessionsAsync(adminId, ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("auth.sign_out", AdminAuthAuditEntry.Succeeded, AdminContext.ActorOf(http.User), "admin", adminId.ToString()), ct).ConfigureAwait(false);
                    return true;
                },
                http.RequestAborted).ConfigureAwait(false);
        }

        await http.SignOutAsync(AdminKitAuthentication.Scheme).ConfigureAwait(false);
        DeletePendingCookie(http);
    }

    /// <summary>
    /// Signs the current session in again after a change of the own account (new stamp, name or
    /// <c>amr</c>): the same <c>auth_time</c>, so the absolute limit does not restart. Only the other
    /// sessions end at their next stamp check.
    /// <para>
    /// One read of the admin row: the new cookie is issued only when the row's
    /// <c>security_stamp</c> equals <paramref name="expectedStamp"/> and the admin is active. Else
    /// the session was revoked (sign out everywhere, a password or MFA reset, deactivate, delete)
    /// within the stamp validation interval: the session is signed out and false comes back.
    /// </para>
    /// </summary>
    /// <param name="http">The request of the signed-in admin.</param>
    /// <param name="mfa">The new <c>amr</c>: true adds <c>mfa</c>; null keeps the one of the session.</param>
    /// <param name="expectedStamp">
    /// The stamp that the session may continue with: the session's own stamp claim, or the stamp
    /// that a change of this session wrote after it checked the session's stamp in its unit.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<bool> RefreshAsync(HttpContext http, bool? mfa, string? expectedStamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var adminId = AdminClaims.GetAdminId(http.User) ?? throw new InvalidOperationException("No admin is signed in.");
        var admin = await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => new { a.DisplayName, a.Email, a.SecurityStamp, a.IsActive }).SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (admin is null || !admin.IsActive || !SameStamp(admin.SecurityStamp, expectedStamp))
        {
            await EndRevokedSessionAsync(http, admin is null ? "deleted" : !admin.IsActive ? "inactive" : "stamp", cancellationToken).ConfigureAwait(false);
            return false;
        }

        // The same session ID: the row moves to the new stamp. A row that was revoked in the meantime ends the session.
        if (AdminClaims.GetSessionId(http.User) is not { } sessionId || !await sessions.ContinueAsync(sessionId, admin.SecurityStamp, cancellationToken).ConfigureAwait(false))
        {
            await EndRevokedSessionAsync(http, "revoked", cancellationToken).ConfigureAwait(false);
            return false;
        }

        await IssueAsync(http, adminId, admin.DisplayName, admin.Email, admin.SecurityStamp, mfa ?? AdminClaims.IsMfa(http.User), AdminClaims.GetAuthTime(http.User), sessionId).ConfigureAwait(false);
        return true;
    }

    /// <summary>The security stamp of the session (the claim from its sign-in), or null.</summary>
    public static string? SessionStamp(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.User.FindFirst(AdminClaims.Stamp)?.Value;
    }

    /// <summary>True when the two stamps are equal (fixed time); false when one is null.</summary>
    public static bool SameStamp(string? stored, string? session) =>
        stored is not null && session is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(stored), Encoding.UTF8.GetBytes(session));

    /// <summary>
    /// Ends a session that was revoked before its next stamp check: deletes the cookies (no stamp
    /// renewal: the revocation already ended the other sessions) and audits <c>auth.session.revoked</c>.
    /// </summary>
    public async Task EndRevokedSessionAsync(HttpContext http, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (AdminClaims.GetAdminId(http.User) is { } adminId)
        {
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await audit.WriteAsync(new AdminAuthAuditEntry("auth.session.revoked", AdminAuthAuditEntry.Failed, AdminContext.ActorOf(http.User), "admin", adminId.ToString(), reason), ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }

        await http.SignOutAsync(AdminKitAuthentication.Scheme).ConfigureAwait(false);
        DeletePendingCookie(http);
        http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());
    }

    /// <summary>
    /// After <c>/setup</c> or an invitation accept: with <see cref="AdminMfaPolicy.Required"/> a
    /// pending sign-in for the enrollment of the new admin, else the login page with a notice.
    /// Returns where the browser goes next.
    /// </summary>
    public async Task<string> StartNewAccountAsync(HttpContext http, Guid adminId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        DeletePendingCookie(http);
        if (options.Value.Mfa != AdminMfaPolicy.Required)
        {
            return AdminBase(http) + "/login?signin=created";
        }

        var stamp = await ExecuteAsync(c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.SecurityStamp).SingleAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        await StartPendingAsync(http, adminId, stamp, PendingStep.Enroll, AdminBase(http) + "/", cancellationToken).ConfigureAwait(false);
        return AdminBase(http) + "/login/enroll";
    }

    /// <summary>True when the admin has MFA on (the step-up needs it; else the profile enrollment).</summary>
    public Task<bool> HasMfaAsync(Guid adminId, CancellationToken cancellationToken) =>
        ExecuteAsync(c => c.Admins.AsNoTracking().AnyAsync(a => a.Id == adminId && a.MfaEnabled, cancellationToken), cancellationToken);

    /// <summary>
    /// The step-up of a signed-in session without <c>amr=mfa</c>: a TOTP code (it counts toward the
    /// lockout, and a time step is accepted once; a pending sign-in of the admin elsewhere stays
    /// valid). On success the session gets <c>amr=pwd mfa</c> with the same <c>auth_time</c>.
    /// </summary>
    public async Task<SignInStepResult> StepUpAsync(HttpContext http, string code, string? returnUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var adminId = AdminClaims.GetAdminId(http.User) ?? throw new InvalidOperationException("No admin is signed in.");
        var result = await credentials.CheckTotpAsync(adminId, code ?? string.Empty, null, cancellationToken).ConfigureAwait(false);
        var succeeded = result.Outcome == CredentialOutcome.Succeeded;
        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var entry = new AdminAuthAuditEntry("auth.step_up", succeeded ? AdminAuthAuditEntry.Succeeded : AdminAuthAuditEntry.Failed,
                    AdminContext.ActorOf(http.User), "admin", adminId.ToString(), succeeded ? null : FailureReason(result.Outcome));
                await audit.WriteAsync(entry, ct).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (!succeeded)
        {
            return SignInStepResult.Failed(result.Outcome);
        }

        // A session that was revoked after its last stamp check gets no new cookie.
        if (!await RefreshAsync(http, mfa: true, SessionStamp(http), cancellationToken).ConfigureAwait(false))
        {
            return new SignInStepResult(CredentialOutcome.Inactive, LoginAgain(http));
        }

        return new SignInStepResult(CredentialOutcome.Succeeded, AdminReturnUrl.Resolve(returnUrl, AdminBase(http)));
    }

    private async Task<SignInStepResult> CompleteAsync(HttpContext http, PendingSignIn pending, CancellationToken cancellationToken)
    {
        await SignInAsync(http, pending.AdminId, mfa: true, cancellationToken).ConfigureAwait(false);
        DeletePendingCookie(http);
        return new SignInStepResult(CredentialOutcome.Succeeded, pending.ReturnUrl);
    }

    private static string FailureReason(CredentialOutcome outcome) => outcome switch
    {
        CredentialOutcome.LockedOut => "locked_out",
        CredentialOutcome.Inactive => "inactive",
        CredentialOutcome.Replay => "replay",
        CredentialOutcome.SecretUnreadable => "secret_unreadable",
        _ => "totp",
    };

    private static SignInStepResult EndPending(HttpContext http, CredentialOutcome outcome)
    {
        DeletePendingCookie(http);
        return new SignInStepResult(outcome, LoginAgain(http));
    }

    // A new cookie value at every sign-in (no fixation): the ticket is new, with a new auth_time
    // (or the auth_time of the session that it replaces, so the absolute limit does not restart).
    private async Task SignInAsync(HttpContext http, Guid adminId, bool mfa, CancellationToken cancellationToken, DateTimeOffset? authTime = null)
    {
        var admin = await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => new { a.DisplayName, a.Email, a.SecurityStamp }).SingleAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var sessionId = Guid.CreateVersion7();
        var start = new AdminSessionStart(
            sessionId,
            adminId,
            admin.SecurityStamp,
            AdminSessionText.Device(http.Request.Headers.UserAgent.ToString()),
            AdminSessionText.Ip(http.Connection.RemoteIpAddress),
            now,
            (authTime ?? now) + options.Value.Session.AbsoluteTimeout);
        await sessions.StartAsync(start, cancellationToken).ConfigureAwait(false);
        await IssueAsync(http, adminId, admin.DisplayName, admin.Email, admin.SecurityStamp, mfa, authTime, sessionId).ConfigureAwait(false);
    }

    private async Task IssueAsync(HttpContext http, Guid adminId, string displayName, string email, string stamp, bool mfa, DateTimeOffset? authTime, Guid sessionId)
    {
        var now = time.GetUtcNow();
        var principal = AdminClaims.Create(adminId, displayName, email, stamp, authTime ?? now, mfa, sessionId);
        var properties = new AuthenticationProperties { IsPersistent = false };
        AdminClaims.SetChecked(properties, now);
        await http.SignInAsync(AdminKitAuthentication.Scheme, principal, properties).ConfigureAwait(false);
        http.User = principal;
    }

    private async Task StartPendingAsync(HttpContext http, Guid adminId, string stamp, string step, string returnUrl, CancellationToken cancellationToken)
    {
        var (nonce, hash) = AdminSecrets.CreateToken();
        await unitOfWork.ExecuteAsync(
            ct => ExecuteAsync(
                c => step == PendingStep.Enroll
                    // A new enrollment always shows a new secret: a secret that an earlier viewer
                    // (for example somebody with only the password) saw never becomes live.
                    ? c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                        s => s.SetProperty(a => a.PendingSignInHash, hash).SetProperty(a => a.PendingSignInStep, step)
                            .SetProperty(a => a.TotpPendingSecret, (byte[]?)null).SetProperty(a => a.Version, a => a.Version + 1),
                        ct)
                    : c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                        s => s.SetProperty(a => a.PendingSignInHash, hash).SetProperty(a => a.PendingSignInStep, step), ct),
                ct),
            cancellationToken).ConfigureAwait(false);

        var payload = new PendingPayload(adminId, stamp, nonce, step, returnUrl, (time.GetUtcNow() + PendingLifetime).ToUnixTimeSeconds());
        var value = Base64Url.EncodeToString(_pendingProtector.Protect(JsonSerializer.SerializeToUtf8Bytes(payload)));
        http.Response.Cookies.Append(PendingCookieName, value, PendingCookieOptions(http, PendingLifetime));
    }

    private PendingPayload? ReadPendingCookie(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(PendingCookieName, out var value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PendingPayload>(_pendingProtector.Unprotect(Base64Url.DecodeFromChars(value)));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    public static void DeletePendingCookie(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.Request.Cookies.ContainsKey(PendingCookieName) || http.Response.Headers.SetCookie.Any(c => c?.StartsWith(PendingCookieName + "=", StringComparison.Ordinal) == true))
        {
            http.Response.Cookies.Delete(PendingCookieName, PendingCookieOptions(http, null));
        }
    }

    private static CookieOptions PendingCookieOptions(HttpContext http, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = AdminBase(http).Value,
        MaxAge = maxAge,
        IsEssential = true,
    };

    private async Task<T> ExecuteAsync<T>(Func<AdminKitDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await work(context).ConfigureAwait(false);
        }
    }

    private sealed record PendingPayload(Guid AdminId, string Stamp, string Nonce, string Step, string ReturnUrl, long Expires);
}
