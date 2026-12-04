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
                await ExecuteAsync(c => c.Database.ExecuteSqlAsync(
                    $"""
                    UPDATE admin.admins SET access_failed_count = 0, lockout_end = NULL, last_sign_in_at = {now},
                        pending_sign_in_hash = NULL, pending_sign_in_step = NULL
                    WHERE id = {adminId}
                    """,
                    ct), ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuthAuditEntry("auth.sign_in", AdminAuthAuditEntry.Succeeded, AdminActor.Anonymous, "admin", adminId.ToString(), "pwd"), ct).ConfigureAwait(false);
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
            var base32 = Base32.Encode(secret);
            var uri = AdminEnrollmentService.OtpAuthUri(options.Value.TotpIssuer ?? string.Empty, email, base32);
            return new EnrollmentStart(base32, uri, AdminEnrollmentService.QrSvg(uri));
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

    /// <summary>Deletes the <c>AdminKit</c> cookie and the pending cookie.</summary>
    /// <summary>
    /// Deletes the <c>AdminKit</c> cookie and the pending cookie, and renews the security stamp: every
    /// other session of the admin (other tabs and circuits of this browser, and other devices) ends
    /// at its next stamp check, at most one <see cref="AdminSessionOptions.SecurityStampValidationInterval"/> later.
    /// </summary>
    public async Task SignOutAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (AdminClaims.GetAdminId(http.User) is { } adminId)
        {
            await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await securityStamp.RenewAsync(adminId, ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry("auth.sign_out", AdminAuthAuditEntry.Succeeded, new AdminActor(adminId.ToString(), adminId.ToString(), AdminActorKind.Admin), "admin", adminId.ToString()), ct).ConfigureAwait(false);
                    return true;
                },
                http.RequestAborted).ConfigureAwait(false);
        }

        await http.SignOutAsync(AdminKitAuthentication.Scheme).ConfigureAwait(false);
        DeletePendingCookie(http);
    }

    private async Task<SignInStepResult> CompleteAsync(HttpContext http, PendingSignIn pending, CancellationToken cancellationToken)
    {
        await SignInAsync(http, pending.AdminId, mfa: true, cancellationToken).ConfigureAwait(false);
        DeletePendingCookie(http);
        return new SignInStepResult(CredentialOutcome.Succeeded, pending.ReturnUrl);
    }

    private static SignInStepResult EndPending(HttpContext http, CredentialOutcome outcome)
    {
        DeletePendingCookie(http);
        return new SignInStepResult(outcome, LoginAgain(http));
    }

    // A new cookie value at every sign-in (no fixation): the ticket is new, with a new auth_time.
    private async Task SignInAsync(HttpContext http, Guid adminId, bool mfa, CancellationToken cancellationToken)
    {
        var admin = await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => new { a.DisplayName, a.Email, a.SecurityStamp }).SingleAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var principal = AdminClaims.Create(adminId, admin.DisplayName, admin.Email, admin.SecurityStamp, now, mfa);
        var properties = new AuthenticationProperties { IsPersistent = false };
        AdminClaims.SetChecked(properties, now);
        await http.SignInAsync(AdminKitAuthentication.Scheme, principal, properties).ConfigureAwait(false);
    }

    private async Task StartPendingAsync(HttpContext http, Guid adminId, string stamp, string step, string returnUrl, CancellationToken cancellationToken)
    {
        var (nonce, hash) = AdminSecrets.CreateToken();
        await unitOfWork.ExecuteAsync(
            ct => ExecuteAsync(
                c => step == PendingStep.Enroll
                    // A new enrollment always shows a new secret: a secret that an earlier viewer
                    // (for example somebody with only the password) saw never becomes live.
                    ? c.Database.ExecuteSqlAsync($"UPDATE admin.admins SET pending_sign_in_hash = {hash}, pending_sign_in_step = {step}, totp_pending_secret = NULL, version = version + 1 WHERE id = {adminId}", ct)
                    : c.Database.ExecuteSqlAsync($"UPDATE admin.admins SET pending_sign_in_hash = {hash}, pending_sign_in_step = {step} WHERE id = {adminId}", ct),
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
