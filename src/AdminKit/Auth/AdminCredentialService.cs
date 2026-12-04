using System.Security.Cryptography;
using AdminKit.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Auth;

/// <summary>The outcome of a credential check. The sign-in pages show one generic message for every failure.</summary>
internal enum CredentialOutcome
{
    Succeeded = 0,

    /// <summary>Wrong password or code, unknown email, or a code that is not well formed.</summary>
    Failed = 1,

    /// <summary>The account is locked; no check ran against its real values.</summary>
    LockedOut = 2,

    /// <summary>The account is deactivated.</summary>
    Inactive = 3,

    /// <summary>A TOTP step that was already accepted, or a pending sign-in nonce that was already used.</summary>
    Replay = 4,

    /// <summary>The TOTP secret cannot be decrypted (Data Protection key lost); the admin uses a recovery code.</summary>
    SecretUnreadable = 5,
}

/// <summary>The result of a password check. The admin fields are set on success.</summary>
internal sealed record PasswordCheckResult(CredentialOutcome Outcome, Guid? AdminId = null, bool MfaEnabled = false, string? SecurityStamp = null);

/// <summary>The result of a TOTP or recovery code check.</summary>
internal sealed record CodeCheckResult(CredentialOutcome Outcome, int? RecoveryCodesLeft = null);

/// <summary>
/// Password, TOTP and recovery code checks with the lockout. Every attempt for a known admin first
/// reserves itself with one atomic <c>UPDATE</c> (count and lockout check together, before the
/// verify), so a parallel burst cannot run more verifies than the lockout allows. Password, TOTP
/// and recovery codes share one counter. Only a step that completes a sign-in resets it. The
/// checks throw <see cref="InvalidOperationException"/> inside an open unit of work.
/// </summary>
internal sealed partial class AdminCredentialService(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminPasswordHasher passwordHasher,
    IAdminTotpVerifier totpVerifier,
    AdminTotpSecretProtector secretProtector,
    IAdminAuthAuditHook audit,
    IOptions<AdminKitOptions> options,
    TimeProvider time,
    ILogger<AdminCredentialService> logger)
{
    private const string SignInAction = "auth.sign_in";
    private const string MfaAction = "auth.mfa";

    /// <summary>
    /// Checks the password. The hasher runs exactly once for every outcome. A success does not
    /// reset the failure counter: only the step that completes the sign-in does, so a known password cannot buy new TOTP guesses.
    /// </summary>
    public async Task<PasswordCheckResult> CheckPasswordAsync(string email, string password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(password);
        EnsureNoOpenUnit();

        var adminId = await FindIdAsync(AdminEmail.Normalize(email), cancellationToken).ConfigureAwait(false);
        if (adminId is not { } id)
        {
            passwordHasher.Verify(null, password);
            return new PasswordCheckResult(CredentialOutcome.Failed);
        }

        var reserved = await ReserveAsync(id, cancellationToken).ConfigureAwait(false);
        if (reserved is null)
        {
            passwordHasher.Verify(null, password);
            await AuditFailureAsync(SignInAction, id, "locked_out", lockedNow: false, cancellationToken).ConfigureAwait(false);
            return new PasswordCheckResult(CredentialOutcome.LockedOut);
        }

        var verification = passwordHasher.Verify(reserved.PasswordHash, password);
        if (!reserved.IsActive)
        {
            await AuditFailureAsync(SignInAction, id, "inactive", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new PasswordCheckResult(CredentialOutcome.Inactive);
        }

        if (verification == PasswordVerificationResult.Failed)
        {
            await AuditFailureAsync(SignInAction, id, "password", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new PasswordCheckResult(CredentialOutcome.Failed);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            var hash = passwordHasher.Hash(password);
            await unitOfWork.ExecuteAsync(
                ct => ExecuteAsync(c => c.Database.ExecuteSqlAsync($"UPDATE admin.admins SET password_hash = {hash} WHERE id = {id}", ct), ct),
                cancellationToken).ConfigureAwait(false);
        }

        return new PasswordCheckResult(CredentialOutcome.Succeeded, id, reserved.MfaEnabled, reserved.SecurityStamp);
    }

    /// <summary>
    /// Checks a TOTP code. With <paramref name="pendingNonceHash"/> (a pending sign-in) the success
    /// write also needs the stored nonce and clears it, so a pending sign-in completes once.
    /// Without it (step-up, profile checks) the pending columns stay. Either way a time step is
    /// accepted once: two parallel posts of one code give one success.
    /// </summary>
    public async Task<CodeCheckResult> CheckTotpAsync(Guid adminId, string code, byte[]? pendingNonceHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        EnsureNoOpenUnit();

        var reserved = await ReserveAsync(adminId, cancellationToken).ConfigureAwait(false);
        if (reserved is null)
        {
            await AuditFailureAsync(MfaAction, adminId, "locked_out", lockedNow: false, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.LockedOut);
        }

        if (!reserved.IsActive)
        {
            await AuditFailureAsync(MfaAction, adminId, "inactive", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.Inactive);
        }

        var normalized = string.Concat(code.Where(c => !char.IsWhiteSpace(c)));
        if (!AdminTotp.IsWellFormed(normalized) || reserved.TotpSecret is null)
        {
            await AuditFailureAsync(MfaAction, adminId, "totp", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.Failed);
        }

        if (secretProtector.TryUnprotect(reserved.TotpSecret) is not { } secret)
        {
            LogTotpSecretUnreadable(logger, adminId);
            return new CodeCheckResult(CredentialOutcome.SecretUnreadable);
        }

        TotpMatch match;
        try
        {
            match = totpVerifier.Verify(secret, normalized, reserved.TotpLastTimeStep, time.GetUtcNow());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }

        if (match.Kind != TotpMatchKind.Match)
        {
            var reason = match.Kind == TotpMatchKind.Replay ? "replay" : "totp";
            await AuditFailureAsync(MfaAction, adminId, reason, reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(match.Kind == TotpMatchKind.Replay ? CredentialOutcome.Replay : CredentialOutcome.Failed);
        }

        var now = time.GetUtcNow();
        var step = match.Step;
        var accepted = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                var rows = await ExecuteAsync(
                    c => pendingNonceHash is null
                        ? c.Database.ExecuteSqlAsync(
                            $"""
                            UPDATE admin.admins
                            SET totp_last_time_step = {step}, access_failed_count = 0, lockout_end = NULL
                            WHERE id = {adminId} AND (totp_last_time_step IS NULL OR totp_last_time_step < {step})
                            """,
                            ct)
                        : c.Database.ExecuteSqlAsync(
                            $"""
                            UPDATE admin.admins
                            SET totp_last_time_step = {step}, access_failed_count = 0, lockout_end = NULL,
                                pending_sign_in_hash = NULL, pending_sign_in_step = NULL, last_sign_in_at = {now}
                            WHERE id = {adminId} AND (totp_last_time_step IS NULL OR totp_last_time_step < {step})
                              AND pending_sign_in_hash = {pendingNonceHash}
                            """,
                            ct),
                    ct).ConfigureAwait(false);
                if (rows == 1)
                {
                    await audit.WriteAsync(Entry(MfaAction, AdminAuthAuditEntry.Succeeded, adminId, "totp"), ct).ConfigureAwait(false);
                }

                return rows == 1;
            },
            cancellationToken).ConfigureAwait(false);

        if (!accepted)
        {
            await AuditFailureAsync(MfaAction, adminId, "replay", lockedNow: false, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.Replay);
        }

        return new CodeCheckResult(CredentialOutcome.Succeeded);
    }

    /// <summary>
    /// Checks a recovery code and marks it used. A code is consumed once (<c>used_at IS NULL</c> in
    /// the write); the counter reset and, with <paramref name="pendingNonceHash"/>, the nonce clear
    /// commit with it or not at all.
    /// </summary>
    public async Task<CodeCheckResult> CheckRecoveryCodeAsync(Guid adminId, string code, byte[]? pendingNonceHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(code);
        EnsureNoOpenUnit();

        var reserved = await ReserveAsync(adminId, cancellationToken).ConfigureAwait(false);
        if (reserved is null)
        {
            await AuditFailureAsync(MfaAction, adminId, "locked_out", lockedNow: false, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.LockedOut);
        }

        if (!reserved.IsActive)
        {
            await AuditFailureAsync(MfaAction, adminId, "inactive", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.Inactive);
        }

        if (AdminSecrets.NormalizeRecoveryCode(code) is not { } normalized)
        {
            await AuditFailureAsync(MfaAction, adminId, "recovery_code", reserved.LockedNow, cancellationToken).ConfigureAwait(false);
            return new CodeCheckResult(CredentialOutcome.Failed);
        }

        var hash = AdminSecrets.HashRecoveryCode(normalized);
        var now = time.GetUtcNow();
        CodeCheckResult result;
        try
        {
            result = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    var consumed = await ExecuteAsync(
                        c => c.Database.ExecuteSqlAsync(
                            $"""
                            UPDATE admin.admin_recovery_codes SET used_at = {now}
                            WHERE admin_id = {adminId} AND code_hash = {hash} AND used_at IS NULL
                            """,
                            ct),
                        ct).ConfigureAwait(false);
                    if (consumed != 1)
                    {
                        return new CodeCheckResult(CredentialOutcome.Failed);
                    }

                    var reset = await ExecuteAsync(
                        c => pendingNonceHash is null
                            ? c.Database.ExecuteSqlAsync(
                                $"UPDATE admin.admins SET access_failed_count = 0, lockout_end = NULL WHERE id = {adminId}", ct)
                            : c.Database.ExecuteSqlAsync(
                                $"""
                                UPDATE admin.admins
                                SET access_failed_count = 0, lockout_end = NULL,
                                    pending_sign_in_hash = NULL, pending_sign_in_step = NULL, last_sign_in_at = {now}
                                WHERE id = {adminId} AND pending_sign_in_hash = {pendingNonceHash}
                                """,
                                ct),
                        ct).ConfigureAwait(false);
                    if (reset != 1)
                    {
                        // The nonce was used by a parallel request: roll the code back to unused.
                        throw new NonceAlreadyUsedException();
                    }

                    var left = await ExecuteAsync(
                        c => c.RecoveryCodes.CountAsync(r => r.AdminId == adminId && r.UsedAt == null, ct), ct).ConfigureAwait(false);
                    await audit.WriteAsync(
                        Entry("auth.recovery_code.used", AdminAuthAuditEntry.Succeeded, adminId, $"codes_left={left}"), ct).ConfigureAwait(false);
                    return new CodeCheckResult(CredentialOutcome.Succeeded, left);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (NonceAlreadyUsedException)
        {
            result = new CodeCheckResult(CredentialOutcome.Replay);
        }

        if (result.Outcome != CredentialOutcome.Succeeded)
        {
            var reason = result.Outcome == CredentialOutcome.Replay ? "replay" : "recovery_code";
            await AuditFailureAsync(MfaAction, adminId, reason, reserved.LockedNow, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// The attempt reservation: counts the attempt and checks the lockout in one statement. Null
    /// when the account is locked (no row). An expired lockout starts a new count at 1. It commits
    /// on its own, before the verify, so a failed or broken verify cannot give the attempt back.
    /// </summary>
    internal Task<ReservedAdmin?> ReserveAsync(Guid adminId, CancellationToken cancellationToken)
    {
        EnsureNoOpenUnit();
        var signIn = options.Value.SignIn;
        var max = signIn.MaxFailedAttempts;
        var now = time.GetUtcNow();
        var lockoutEnd = now + signIn.LockoutDuration;
        return unitOfWork.ExecuteAsync(
            ct => ExecuteAsync(
                async c => (await c.Database.SqlQuery<ReservedAdmin>(
                    $"""
                    UPDATE admin.admins
                    SET access_failed_count = CASE WHEN lockout_end IS NOT NULL THEN 1 ELSE access_failed_count + 1 END,
                        lockout_end = CASE WHEN (CASE WHEN lockout_end IS NOT NULL THEN 1 ELSE access_failed_count + 1 END) >= {max}
                                           THEN {lockoutEnd} ELSE NULL END
                    WHERE id = {adminId} AND (lockout_end IS NULL OR lockout_end <= {now})
                    RETURNING password_hash AS "PasswordHash", is_active AS "IsActive", mfa_enabled AS "MfaEnabled",
                              totp_secret AS "TotpSecret", totp_last_time_step AS "TotpLastTimeStep",
                              security_stamp AS "SecurityStamp", lockout_end IS NOT NULL AS "LockedNow"
                    """).ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault(),
                ct),
            cancellationToken);
    }

    // Every check commits its own units: the reservation before the verify, and the success write
    // with its rollback rules. Inside an open unit they would join it, so a later rollback of the
    // caller would give the counted attempt back (a lockout bypass) or keep a consumed recovery code.
    private void EnsureNoOpenUnit()
    {
        if (unitOfWork.Current is not null)
        {
            throw new InvalidOperationException(
                "Credential checks commit their own transactions and must not run inside IAdminUnitOfWork.ExecuteAsync. Call them outside the unit of work.");
        }
    }

    private async Task<Guid?> FindIdAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            c => c.Admins.AsNoTracking().Where(a => a.NormalizedEmail == normalizedEmail).Select(a => (Guid?)a.Id).SingleOrDefaultAsync(cancellationToken),
            cancellationToken).ConfigureAwait(false);

    private async Task<T> ExecuteAsync<T>(Func<AdminKitDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await work(context).ConfigureAwait(false);
        }
    }

    private Task<bool> AuditFailureAsync(string action, Guid adminId, string reason, bool lockedNow, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(
            async ct =>
            {
                await audit.WriteAsync(Entry(action, AdminAuthAuditEntry.Failed, adminId, reason), ct).ConfigureAwait(false);
                if (lockedNow)
                {
                    await audit.WriteAsync(
                        new AdminAuthAuditEntry("auth.locked_out", AdminAuthAuditEntry.Succeeded, AdminActor.Anonymous, "admin", adminId.ToString()), ct).ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken);

    private static AdminAuthAuditEntry Entry(string action, string outcome, Guid adminId, string reason) =>
        new(action, outcome, AdminActor.Anonymous, "admin", adminId.ToString(), reason);

    [LoggerMessage(EventId = 100, Level = LogLevel.Error, Message = "TotpSecretUnreadable: the TOTP secret of admin {AdminId} cannot be decrypted. The Data Protection key that encrypted it is not in the key ring. The admin can sign in with a recovery code and enroll again.")]
    private static partial void LogTotpSecretUnreadable(ILogger logger, Guid adminId);

    private sealed class NonceAlreadyUsedException : Exception;
}

/// <summary>The row values that the attempt reservation returns.</summary>
internal sealed class ReservedAdmin
{
    public required string PasswordHash { get; init; }

    public bool IsActive { get; init; }

    public bool MfaEnabled { get; init; }

    public byte[]? TotpSecret { get; init; }

    public long? TotpLastTimeStep { get; init; }

    public required string SecurityStamp { get; init; }

    /// <summary>True when this attempt started the lockout.</summary>
    public bool LockedNow { get; init; }
}
