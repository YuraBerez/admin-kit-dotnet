using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.FeatureFlags;

/// <summary>The result kinds of a set or a reset.</summary>
internal enum FlagChangeStatus
{
    Saved,
    Invalid,
    Refused,
    NeedsConfirmation,
    Conflict,
    NotFound,

    /// <summary>A preview: the change passed every step before the write, and nothing was written.</summary>
    Preview,
}

/// <summary>The stable codes of a <see cref="FlagChangeResult"/> for callers that must not show the texts.</summary>
internal static class FlagChangeCodes
{
    public const string ReasonRequired = "reason_required";
    public const string ValueNotValid = "value_not_valid";
    public const string NoOverride = "no_override";
    public const string DynamicReset = "dynamic_reset";
    public const string Quota = "quota";
    public const string OptionsInvalid = "options_invalid";
    public const string RuleError = "rule_error";
    public const string RuleWarning = "rule_warning";
    public const string VersionMismatch = "version_mismatch";
    public const string ConcurrentChange = "concurrent_change";
    public const string NotDeclared = "not_declared";
}

/// <summary>A value and where it comes from, before or after a change.</summary>
internal sealed record FlagValueState(string? Value, FlagSource Source);

/// <summary>The result of a set or a reset, with the texts for the admin.</summary>
internal sealed record FlagChangeResult(FlagChangeStatus Status, IReadOnlyList<string> Messages)
{
    /// <summary>A stable code (<see cref="FlagChangeCodes"/>), or null. The texts are for the page; a caller that must not copy host text uses the code.</summary>
    public string? Code { get; init; }

    /// <summary>The number of distinct warnings of the new state, or null when the step did not count them.</summary>
    public int? WarningCount { get; init; }

    /// <summary>The value before a preview or a saved change.</summary>
    public FlagValueState? Before { get; init; }

    /// <summary>The value after a preview or a saved change.</summary>
    public FlagValueState? After { get; init; }

    public static FlagChangeResult Of(FlagChangeStatus status, params string[] messages) => new(status, messages);

    public static FlagChangeResult Coded(FlagChangeStatus status, string code, params string[] messages) => new(status, messages) { Code = code };
}

/// <summary>One declared key on the list.</summary>
internal sealed record FlagListRow(
    FlagDeclaration Declaration,
    string? Value,
    FlagSource Source,
    string? ConfigurationValue,
    bool ConfigurationValueValid,
    FlagRow? Override,
    FlagIgnoreCause? Ignored,
    FlagRow? IgnoredRow,
    IReadOnlyList<FlagIssue> Issues);

/// <summary>The list of the page: the declared keys and the rows of keys that are not declared.</summary>
internal sealed record FlagsList(
    bool OverridesReadable,
    IReadOnlyList<FlagListRow> Rows,
    IReadOnlyList<(FlagRow Row, FlagIgnoreCause Cause)> NotDeclared,
    FlagDynamicList? Dynamic = null);

/// <summary>The dynamic keys of the list with the quota (plan 3.4); null on the list when they are not on.</summary>
internal sealed record FlagDynamicList(DynamicKeySettings Settings, IReadOnlyList<FlagDynamicRow> Rows, long Bytes)
{
    public bool QuotaReached => Rows.Count >= Settings.MaxKeys;
}

/// <summary>
/// The only path from the UI to the overrides (plan 7). Each method checks its permission first. A write
/// checks the value, then reads the table fresh, then runs the options checks and the rules on that
/// state, then writes under the lock with the version set check, then applies the change in this process.
/// </summary>
internal sealed partial class FlagsService(
    IAdminAuthorization authorization,
    FlagsSettings settings,
    IFlagRowReader reader,
    FlagsConfiguration configuration,
    FlagRuleRunner rules,
    FlagChecks checks,
    IFlagWriter writer,
    FlagsPoller poller,
    ILogger<FlagsService> logger)
{
    public const string TargetType = "feature_flag";
    public const int ReasonMaxLength = 1000;

    /// <summary>A test seam: runs after the checks, before the write (the write skew test).</summary>
    internal Func<CancellationToken, Task>? BeforeWrite { get; set; }

    public async Task<FlagsList> ListAsync(CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(FlagsPermissions.View, cancellationToken).ConfigureAwait(false);
        FlagsSnapshot? snapshot = null;
        try
        {
            snapshot = FlagsSnapshot.Create(settings, await reader.ReadAsync(cancellationToken).ConfigureAwait(false), Shadows);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            LogListReadFailed(logger, ex.GetType().Name);
        }

        var state = new FlagsState(settings, snapshot?.Values ?? new Dictionary<string, string>(), configuration.Lower);
        var issues = await rules.RunAsync(state, null, configuration.Configuration, cancellationToken).ConfigureAwait(false);
        var rows = settings.Declarations.Select(d =>
        {
            var lower = state.Lower(d.Key);
            FlagRow? valid = null;
            snapshot?.Valid.TryGetValue(d.Key, out valid);
            var ignored = snapshot?.Ignored.FirstOrDefault(p => string.Equals(p.Key, d.Key, StringComparison.OrdinalIgnoreCase));
            return new FlagListRow(d, state.Effective(d.Key), state.SourceOf(d.Key), lower,
                lower is null || FlagValues.IsValidConfigurationValue(d, lower), valid,
                ignored is { Key: not null } i ? i.Value.Cause : null,
                ignored is { Key: not null } r ? r.Value.Row : null,
                [.. issues.Where(x => string.Equals(x.Key, d.Key, StringComparison.OrdinalIgnoreCase))]);
        }).ToList();
        var notDeclared = snapshot?.Ignored.Values.Where(i => i.Cause is FlagIgnoreCause.NotDeclared or FlagIgnoreCause.DynamicKeysOff).ToList() ?? [];
        var dynamic = settings.Dynamic is { } dynamicSettings
            ? new FlagDynamicList(dynamicSettings, snapshot?.DynamicRows ?? [], snapshot?.DynamicBytes ?? 0)
            : null;
        return new FlagsList(snapshot is not null, rows, notDeclared, dynamic);
    }

    public Task<FlagChangeResult> SetAsync(string key, string? value, int? expectedVersion, string? reason, bool confirmWarnings, CancellationToken cancellationToken) =>
        ChangeAsync(key, value, isReset: false, expectedVersion, reason, confirmWarnings, preview: false, cancellationToken);

    public Task<FlagChangeResult> ResetAsync(string key, int? expectedVersion, string? reason, bool confirmWarnings, CancellationToken cancellationToken) =>
        ChangeAsync(key, null, isReset: true, expectedVersion, reason, confirmWarnings, preview: false, cancellationToken);

    /// <summary>
    /// A set that can stop before the write. With <paramref name="preview"/> it runs every step up to and including
    /// the checks and the rules (with the warnings accepted, so the change shows) and returns
    /// <see cref="FlagChangeStatus.Preview"/> before the write hook, the writer, the poller and the audit entry.
    /// The rules of the host run in a preview, so they must be free of side effects.
    /// </summary>
    public Task<FlagChangeResult> SetAsync(string key, string? value, int? expectedVersion, string? reason, bool confirmWarnings, bool preview, CancellationToken cancellationToken) =>
        ChangeAsync(key, value, isReset: false, expectedVersion, reason, confirmWarnings, preview, cancellationToken);

    /// <summary>A reset that can stop before the write; see <see cref="SetAsync(string, string?, int?, string?, bool, bool, CancellationToken)"/>.</summary>
    public Task<FlagChangeResult> ResetAsync(string key, int? expectedVersion, string? reason, bool confirmWarnings, bool preview, CancellationToken cancellationToken) =>
        ChangeAsync(key, null, isReset: true, expectedVersion, reason, confirmWarnings, preview, cancellationToken);

    private async Task<FlagChangeResult> ChangeAsync(
        string key,
        string? input,
        bool isReset,
        int? expectedVersion,
        string? reason,
        bool confirmWarnings,
        bool preview,
        CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var trimmed = reason?.Trim() ?? string.Empty;
        var declaration = settings.Find(key);
        IReadOnlyList<FlagRow>? rows = null;
        FlagDynamicRow? dynamicRow = null;
        if (declaration is null)
        {
            // A dynamic key is known from the table only. Q10: the row of a key that is no longer
            // declared can only be reset (removed).
            rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (FlagsSnapshot.Create(settings, rows, Shadows).Dynamic.TryGetValue(key, out dynamicRow) && dynamicRow.Declaration is { } synthesized)
            {
                declaration = synthesized;
            }
            else if (isReset)
            {
                return await ResetUndeclaredAsync(key, expectedVersion, trimmed, rows, preview, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return FlagChangeResult.Coded(FlagChangeStatus.NotFound, FlagChangeCodes.NotDeclared, "The key is not declared.");
            }
        }

        if (trimmed.Length is 0 or > ReasonMaxLength)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.ReasonRequired, $"A reason of 1 to {ReasonMaxLength} characters is required.");
        }

        if (isReset && dynamicRow is not null)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.DynamicReset, "A dynamic key has no lower value to go back to. Delete the key instead.");
        }

        string? value = null;
        if (!isReset)
        {
            if (!FlagValues.TryParse(declaration, input, out var canonical, out var error))
            {
                return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.ValueNotValid, error!);
            }

            value = canonical;
        }

        // The fresh read: the checks use the table as it is now, not the configuration of this process.
        rows ??= await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var stored = rows.FirstOrDefault(r => string.Equals(r.Key, declaration.Key, StringComparison.OrdinalIgnoreCase));
        if (stored?.Version != expectedVersion)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Conflict, FlagChangeCodes.VersionMismatch, "Another admin changed this value.");
        }

        if (isReset && stored is null)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.NoOverride, "The key has no override.");
        }

        var snapshot = FlagsSnapshot.Create(settings, rows, Shadows);
        if (dynamicRow is not null && value is not null && settings.Dynamic is { } quota)
        {
            // The quota of all dynamic values (plan 3.4). A value that does not grow is always allowed. The
            // fresh read is the one that the writer checks again under the lock, so the total cannot move.
            var oldBytes = System.Text.Encoding.UTF8.GetByteCount(dynamicRow.Row.Value);
            var newBytes = System.Text.Encoding.UTF8.GetByteCount(value);
            if (newBytes > oldBytes && snapshot.DynamicBytes - oldBytes + newBytes > quota.MaxTotalBytes)
            {
                return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.Quota, "The limit for the size of all values is reached.");
            }
        }

        var state = new FlagsState(settings, snapshot.Values, configuration.Lower);
        var after = state.With(declaration.Key, value);
        var outcome = await checks.RunAsync(state, after, declaration.Key, isReset, confirmWarnings || preview, cancellationToken).ConfigureAwait(false);
        if (outcome.Stop is { } stop)
        {
            return stop;
        }

        var warnings = outcome.Warnings;
        var beforeState = new FlagValueState(state.Effective(declaration.Key), state.SourceOf(declaration.Key));
        var afterState = new FlagValueState(after.Effective(declaration.Key), after.SourceOf(declaration.Key));
        if (preview)
        {
            return new FlagChangeResult(FlagChangeStatus.Preview, []) { WarningCount = warnings.Length, Before = beforeState, After = afterState };
        }

        var entry = new AdminAuditEntry(
            isReset ? "flags.reset" : "flags.set",
            TargetType,
            declaration.Key,
            Before: new { value = state.Effective(declaration.Key), source = state.SourceOf(declaration.Key).ToString() },
            After: new { value = after.Effective(declaration.Key), source = after.SourceOf(declaration.Key).ToString(), warnings },
            Reason: trimmed);
        var versions = rows.ToDictionary(r => r.Key, r => r.Version, StringComparer.Ordinal);
        if (BeforeWrite is { } hook)
        {
            await hook(cancellationToken).ConfigureAwait(false);
        }

        var write = new FlagWrite(declaration, value, stored?.Key, versions, trimmed, entry, stored?.Kind ?? AdminFeatureFlagOverride.DeclaredKind, stored?.ValueSchema);
        if (!await writer.WriteAsync(write, cancellationToken).ConfigureAwait(false))
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Conflict, FlagChangeCodes.ConcurrentChange, "Another admin changed a feature flag. The list was loaded again.");
        }

        await poller.ApplyCommittedAsync(cancellationToken).ConfigureAwait(false);
        return FlagChangeResult.Of(FlagChangeStatus.Saved) with { WarningCount = warnings.Length, Before = beforeState, After = afterState };
    }

    private bool Shadows(string key) => settings.Dynamic is { } dynamic && configuration.LowerShadows(key, dynamic.Prefix);

    // Q10: removes the row of a key that no declaration names. It is not in the configuration (the
    // provider holds declared keys only), so no rule or options check applies; the lock and the
    // version set check of the writer still apply.
    private async Task<FlagChangeResult> ResetUndeclaredAsync(string key, int? expectedVersion, string reason, IReadOnlyList<FlagRow> rows, bool preview, CancellationToken cancellationToken)
    {
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Invalid, FlagChangeCodes.ReasonRequired, $"A reason of 1 to {ReasonMaxLength} characters is required.");
        }

        var stored = rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));
        if (stored is null)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.NotFound, FlagChangeCodes.NotDeclared, "The key is not declared.");
        }

        if (stored.Version != expectedVersion)
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Conflict, FlagChangeCodes.VersionMismatch, "Another admin changed this value.");
        }

        var beforeState = new FlagValueState(stored.Value, FlagSource.Override);
        var afterState = new FlagValueState(null, FlagSource.NotSet);
        if (preview)
        {
            return new FlagChangeResult(FlagChangeStatus.Preview, []) { WarningCount = 0, Before = beforeState, After = afterState };
        }

        var entry = new AdminAuditEntry(
            "flags.reset",
            TargetType,
            stored.Key,
            Before: new { value = stored.Value, source = FlagSource.Override.ToString() },
            After: new { value = (string?)null, source = FlagSource.NotSet.ToString(), warnings = Array.Empty<string>() },
            Reason: reason);
        var versions = rows.ToDictionary(r => r.Key, r => r.Version, StringComparer.Ordinal);
        if (!await writer.WriteAsync(new FlagWrite(null, null, stored.Key, versions, reason, entry), cancellationToken).ConfigureAwait(false))
        {
            return FlagChangeResult.Coded(FlagChangeStatus.Conflict, FlagChangeCodes.ConcurrentChange, "Another admin changed a feature flag. The list was loaded again.");
        }

        return FlagChangeResult.Of(FlagChangeStatus.Saved) with { WarningCount = 0, Before = beforeState, After = afterState };
    }

    [LoggerMessage(EventId = 40, Level = LogLevel.Warning, Message = "AdminKit feature flags: the list cannot read the overrides ({Exception}).")]
    private static partial void LogListReadFailed(ILogger logger, string exception);
}
