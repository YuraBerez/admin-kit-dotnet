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
                ct => ExecuteAsync(c => c.Admins.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PasswordHash, hash), ct), ct),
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
                        ? c.Admins
                            .Where(a => a.Id == adminId && (a.TotpLastTimeStep == null || a.TotpLastTimeStep < step))
                            .ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.TotpLastTimeStep, step).SetProperty(a => a.AccessFailedCount, 0)
                                    .SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null),
                                ct)
                        : c.Admins
                            .Where(a => a.Id == adminId && (a.TotpLastTimeStep == null || a.TotpLastTimeStep < step) && a.PendingSignInHash == pendingNonceHash)
                            .ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.TotpLastTimeStep, step).SetProperty(a => a.AccessFailedCount, 0)
                                    .SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                                    .SetProperty(a => a.PendingSignInHash, (byte[]?)null).SetProperty(a => a.PendingSignInStep, (string?)null)
                                    .SetProperty(a => a.LastSignInAt, now),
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
                        c => c.RecoveryCodes
                            .Where(r => r.AdminId == adminId && r.CodeHash == hash && r.UsedAt == null)
                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.UsedAt, now), ct),
                        ct).ConfigureAwait(false);
                    if (consumed != 1)
                    {
                        return new CodeCheckResult(CredentialOutcome.Failed);
                    }

                    var reset = await ExecuteAsync(
                        c => pendingNonceHash is null
                            ? c.Admins.Where(a => a.Id == adminId).ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null), ct)
                            : c.Admins.Where(a => a.Id == adminId && a.PendingSignInHash == pendingNonceHash).ExecuteUpdateAsync(
                                s => s.SetProperty(a => a.AccessFailedCount, 0).SetProperty(a => a.LockoutEnd, (DateTimeOffset?)null)
                                    .SetProperty(a => a.PendingSignInHash, (byte[]?)null).SetProperty(a => a.PendingSignInStep, (string?)null)
                                    .SetProperty(a => a.LastSignInAt, now),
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
                async c =>
                {
                    // One conditional UPDATE counts the attempt and checks the lockout (the SET
                    // expressions read the old row). It locks the row to the commit, so the read
                    // after it in the same transaction sees this attempt's values.
                    var counted = await c.Admins
                        .Where(a => a.Id == adminId && (a.LockoutEnd == null || a.LockoutEnd <= now))
                        .ExecuteUpdateAsync(
                            s => s.SetProperty(a => a.AccessFailedCount, a => a.LockoutEnd != null ? 1 : a.AccessFailedCount + 1)
                                .SetProperty(
                                    a => a.LockoutEnd,
                                    a => (a.LockoutEnd != null ? 1 : a.AccessFailedCount + 1) >= max ? lockoutEnd : (DateTimeOffset?)null),
                            ct).ConfigureAwait(false);
                    return counted == 0
                        ? null
                        : await c.Admins.AsNoTracking().Where(a => a.Id == adminId).Select(a => new ReservedAdmin
                        {
                            PasswordHash = a.PasswordHash,
                            IsActive = a.IsActive,
                            MfaEnabled = a.MfaEnabled,
                            TotpSecret = a.TotpSecret,
                            TotpLastTimeStep = a.TotpLastTimeStep,
                            SecurityStamp = a.SecurityStamp,
                            LockedNow = a.LockoutEnd != null,
                        }).SingleAsync(ct).ConfigureAwait(false);
                },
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
