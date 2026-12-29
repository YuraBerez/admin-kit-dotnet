using System.Security.Cryptography;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Net.Codecrete.QrCodeGenerator;

namespace AdminKit.Auth;

/// <summary>What the enrollment page shows: the secret, its URI and the QR code.</summary>
internal sealed record EnrollmentStart(string SecretBase32, string Uri, string QrSvg);

/// <summary>The result of an enrollment confirm. <see cref="RecoveryCodes"/> and <see cref="SecurityStamp"/> are set on success.</summary>
internal sealed record EnrollmentResult(CredentialOutcome Outcome, IReadOnlyList<string>? RecoveryCodes = null, string? SecurityStamp = null);

/// <summary>
/// TOTP enrollment. The new secret waits in <c>totp_pending_secret</c> and becomes live only on
/// confirm, so an abandoned enrollment leaves the live secret working. The confirm counts as a
/// code attempt (the lockout applies) and, in one unit of work, moves the secret, accepts the time
/// step, turns MFA on, writes a new recovery code set, renews the stamp and clears the pending
/// sign-in nonce.
/// </summary>
internal sealed class AdminEnrollmentService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminCredentialService credentials,
    IAdminTotpVerifier totpVerifier,
    AdminTotpSecretProtector secretProtector,
    IAdminAuthAuditHook audit,
    TimeProvider time)
{
    /// <summary>The audit action of an enrollment confirm, <c>succeeded</c> or <c>failed</c>.</summary>
    public const string EnrollAction = "admins.mfa.enroll";

    /// <summary>
    /// Drops the pending secret and makes a new one: a re-enrollment always shows a new secret, so a
    /// secret that an earlier viewer saw never becomes live.
    /// </summary>
    public async Task<byte[]> RestartPendingSecretAsync(Guid adminId, CancellationToken cancellationToken)
    {
        await QueryAsync(
            c => c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                s => s.SetProperty(a => a.TotpPendingSecret, (byte[]?)null).SetProperty(a => a.Version, a => a.Version + 1), cancellationToken),
            cancellationToken).ConfigureAwait(false);
        return await GetOrCreatePendingSecretAsync(adminId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the pending secret of the admin; makes one when there is none (or it cannot be decrypted).</summary>
    public async Task<byte[]> GetOrCreatePendingSecretAsync(Guid adminId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var stored = await QueryAsync(c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.TotpPendingSecret).SingleOrDefaultAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            if (stored is not null && secretProtector.TryUnprotect(stored) is { } existing)
            {
                return existing;
            }

            var secret = RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes);
            var protectedSecret = secretProtector.Protect(secret);

            // Only replaces the value that was read, so two parallel page loads show one secret.
            var rows = await QueryAsync(
                c => (stored is null
                        ? c.Admins.Where(a => a.Id == adminId && a.TotpPendingSecret == null)
                        : c.Admins.Where(a => a.Id == adminId && a.TotpPendingSecret == stored))
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpPendingSecret, protectedSecret).SetProperty(a => a.Version, a => a.Version + 1), cancellationToken),
                cancellationToken).ConfigureAwait(false);
            if (rows == 1)
            {
                return secret;
            }
        }

        throw new InvalidOperationException("The pending TOTP secret changed during the enrollment start.");
    }

    /// <summary>
    /// Checks <paramref name="code"/> against the pending secret and completes the enrollment.
    /// <paramref name="pendingNonceHash"/> is the nonce of the pending sign-in; the confirm writes
    /// only while it is stored, and clears it. Null for a re-enrollment from the own profile (full
    /// cookie): the pending sign-in columns and the sign-in time stay, and the write needs
    /// <paramref name="expectedStamp"/> (the stamp of the session) and an active admin, so a
    /// session that was revoked in between cannot complete it.
    /// </summary>
    public async Task<EnrollmentResult> ConfirmAsync(Guid adminId, string code, byte[]? pendingNonceHash, CancellationToken cancellationToken, string? expectedStamp = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (pendingNonceHash is null && expectedStamp is null)
        {
            throw new ArgumentException("A re-enrollment without a pending sign-in needs the stamp of the session.", nameof(expectedStamp));
        }

        var reserved = await credentials.ReserveAsync(adminId, cancellationToken).ConfigureAwait(false);
        if (reserved is null)
        {
            return new EnrollmentResult(CredentialOutcome.LockedOut);
        }

        if (!reserved.IsActive)
        {
            return new EnrollmentResult(CredentialOutcome.Inactive);
        }

        var stored = await QueryAsync(c => c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => a.TotpPendingSecret).SingleOrDefaultAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        var normalized = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));
        if (stored is null || !AdminTotp.IsWellFormed(normalized) || secretProtector.TryUnprotect(stored) is not { } secret)
        {
            await AuditAsync(AdminAuthAuditEntry.Failed, adminId, "totp", cancellationToken).ConfigureAwait(false);
            return new EnrollmentResult(CredentialOutcome.Failed);
        }

        TotpMatch match;
        try
        {
            match = totpVerifier.Verify(secret, normalized, null, time.GetUtcNow());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        if (match.Kind != TotpMatchKind.Match)
        {
            await AuditAsync(AdminAuthAuditEntry.Failed, adminId, "totp", cancellationToken).ConfigureAwait(false);
            return new EnrollmentResult(CredentialOutcome.Failed);
        }

        var now = time.GetUtcNow();
        var step = match.Step;
        var stamp = AdminSecrets.CreateSecurityStamp();

        // A new authenticator and new recovery codes also end the MCP tokens (ADR-0024).
        var tokenStamp = AdminSecrets.CreateSecurityStamp();
        var codes = NewRecoveryCodes();
        var accepted = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var context = await contexts.CreateAsync(ct).ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    var rows = pendingNonceHash is null
                        ? await context.Admins
                            .Where(a => a.Id == adminId && a.TotpPendingSecret == stored && a.SecurityStamp == expectedStamp && a.IsActive)
                            .ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.TotpSecret, a => a.TotpPendingSecret).SetProperty(a => a.TotpPendingSecret, (byte[]?)null)
                                    .SetProperty(a => a.TotpLastTimeStep, step).SetProperty(a => a.MfaEnabled, true)
                                    .SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                                    .SetProperty(a => a.SecurityStamp, stamp).SetProperty(a => a.TokenStamp, tokenStamp).SetProperty(a => a.Version, a => a.Version + 1),
                                ct).ConfigureAwait(false)
                        : await context.Admins
                            .Where(a => a.Id == adminId && a.PendingSignInHash == pendingNonceHash && a.TotpPendingSecret == stored)
                            .ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.TotpSecret, a => a.TotpPendingSecret).SetProperty(a => a.TotpPendingSecret, (byte[]?)null)
                                    .SetProperty(a => a.TotpLastTimeStep, step).SetProperty(a => a.MfaEnabled, true)
                                    .SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                                    .SetProperty(a => a.PendingSignInHash, (byte[]?)null).SetProperty(a => a.PendingSignInStep, (string?)null)
                                    .SetProperty(a => a.LastSignInAt, now)
                                    .SetProperty(a => a.SecurityStamp, stamp).SetProperty(a => a.TokenStamp, tokenStamp).SetProperty(a => a.Version, a => a.Version + 1),
                                ct).ConfigureAwait(false);
                    if (rows != 1)
                    {
                        return false;
                    }

                    await ReplaceRecoveryCodesAsync(context, adminId, codes, now, ct).ConfigureAwait(false);
                    var actor = await AdminAuditActors.AdminAsync(context, adminId, ct).ConfigureAwait(false);
                    await audit.WriteAsync(new AdminAuthAuditEntry(EnrollAction, AdminAuthAuditEntry.Succeeded, actor, "admin", adminId.ToString()), ct).ConfigureAwait(false);
                    return true;
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (!accepted)
        {
            await AuditAsync(AdminAuthAuditEntry.Failed, adminId, "replay", cancellationToken).ConfigureAwait(false);
            return new EnrollmentResult(CredentialOutcome.Replay);
        }

        return new EnrollmentResult(CredentialOutcome.Succeeded, codes, stamp);
    }

    /// <summary>A new recovery code set: <see cref="AdminSecrets.RecoveryCodeCount"/> codes, as the admin sees them.</summary>
    public static List<string> NewRecoveryCodes() => [.. Enumerable.Range(0, AdminSecrets.RecoveryCodeCount).Select(_ => AdminSecrets.CreateRecoveryCode())];

    /// <summary>Deletes the recovery codes of the admin and stores the hashes of <paramref name="codes"/>, in the context's unit.</summary>
    public static async Task ReplaceRecoveryCodesAsync(AdminKitDbContext context, Guid adminId, IEnumerable<string> codes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(codes);
        await context.RecoveryCodes.Where(r => r.AdminId == adminId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        context.RecoveryCodes.AddRange(codes.Select(c => new AdminRecoveryCode
        {
            Id = Guid.CreateVersion7(now),
            AdminId = adminId,
            CodeHash = AdminSecrets.HashRecoveryCode(AdminSecrets.NormalizeRecoveryCode(c)!),
            CreatedAt = now,
        }));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What the enrollment page shows for <paramref name="secret"/>: the key, the URI and the QR code.</summary>
    public static EnrollmentStart Start(string issuer, string email, ReadOnlySpan<byte> secret)
    {
        var base32 = Base32.Encode(secret);
        var uri = OtpAuthUri(issuer, email, base32);
        return new EnrollmentStart(base32, uri, QrSvg(uri));
    }

    /// <summary>
    /// The <c>otpauth</c> URI that authenticator apps read:
    /// <c>otpauth://totp/{issuer}:{email}?secret=…&amp;issuer=…&amp;algorithm=SHA1&amp;digits=6&amp;period=30</c>.
    /// </summary>
    public static string OtpAuthUri(string issuer, string email, string secretBase32)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(email);
        var label = Uri.EscapeDataString(issuer) + ":" + Uri.EscapeDataString(email);
        return $"otpauth://totp/{label}?secret={secretBase32}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period=30";
    }

    /// <summary>
    /// The QR code of <paramref name="text"/> as inline SVG (error correction M, border 4). The XML
    /// declaration and the DOCTYPE of the package output are removed: they are not valid inside HTML.
    /// </summary>
    public static string QrSvg(string text)
    {
        var svg = QrCode.EncodeText(text, QrCode.Ecc.Medium).ToSvgString(4);
        var start = svg.IndexOf("<svg", StringComparison.Ordinal);
        return start < 0 ? throw new InvalidOperationException("The QR code renderer returned no <svg> element.") : svg[start..].Trim();
    }

    private Task<bool> AuditAsync(string outcome, Guid adminId, string reason, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                var actor = await QueryAsync(c => AdminAuditActors.AdminAsync(c, adminId, ct), ct).ConfigureAwait(false);
                await audit.WriteAsync(new AdminAuthAuditEntry(EnrollAction, outcome, actor, "admin", adminId.ToString(), reason), ct).ConfigureAwait(false);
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
