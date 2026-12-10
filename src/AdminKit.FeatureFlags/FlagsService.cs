using Microsoft.Extensions.Configuration;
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
}

/// <summary>The result of a set or a reset, with the texts for the admin.</summary>
internal sealed record FlagChangeResult(FlagChangeStatus Status, IReadOnlyList<string> Messages)
{
    public static FlagChangeResult Of(FlagChangeStatus status, params string[] messages) => new(status, messages);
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
internal sealed record FlagsList(bool OverridesReadable, IReadOnlyList<FlagListRow> Rows, IReadOnlyList<(FlagRow Row, FlagIgnoreCause Cause)> NotDeclared);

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
    IServiceProvider services,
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
            snapshot = FlagsSnapshot.Create(settings, await reader.ReadAsync(cancellationToken).ConfigureAwait(false));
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
        return new FlagsList(snapshot is not null, rows, notDeclared);
    }

    public Task<FlagChangeResult> SetAsync(string key, string? value, int? expectedVersion, string? reason, bool confirmWarnings, CancellationToken cancellationToken) =>
        ChangeAsync(key, value, isReset: false, expectedVersion, reason, confirmWarnings, cancellationToken);

    public Task<FlagChangeResult> ResetAsync(string key, int? expectedVersion, string? reason, bool confirmWarnings, CancellationToken cancellationToken) =>
        ChangeAsync(key, null, isReset: true, expectedVersion, reason, confirmWarnings, cancellationToken);

    private async Task<FlagChangeResult> ChangeAsync(
        string key,
        string? input,
        bool isReset,
        int? expectedVersion,
        string? reason,
        bool confirmWarnings,
        CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        var trimmed = reason?.Trim() ?? string.Empty;
        if (settings.Find(key) is not { } declaration)
        {
            // Q10: the row of a key that is no longer declared can only be reset (removed).
            return isReset
                ? await ResetUndeclaredAsync(key, expectedVersion, trimmed, cancellationToken).ConfigureAwait(false)
                : FlagChangeResult.Of(FlagChangeStatus.NotFound, "The key is not declared.");
        }

        if (trimmed.Length is 0 or > ReasonMaxLength)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, $"A reason of 1 to {ReasonMaxLength} characters is required.");
        }

        string? value = null;
        if (!isReset)
        {
            if (!FlagValues.TryParse(declaration, input, out var canonical, out var error))
            {
                return FlagChangeResult.Of(FlagChangeStatus.Invalid, error!);
            }

            value = canonical;
        }

        // The fresh read: the checks use the table as it is now, not the configuration of this process.
        var rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var stored = rows.FirstOrDefault(r => string.Equals(r.Key, declaration.Key, StringComparison.OrdinalIgnoreCase));
        if (stored?.Version != expectedVersion)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed this value.");
        }

        if (isReset && stored is null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, "The key has no override.");
        }

        var snapshot = FlagsSnapshot.Create(settings, rows);
        var state = new FlagsState(settings, snapshot.Values, configuration.Lower);
        var after = state.With(declaration.Key, value);
        if (ValidateOptions(declaration.Key, after) is { Count: > 0 } failures)
        {
            return new FlagChangeResult(FlagChangeStatus.Invalid, failures);
        }

        var change = new AdminFeatureFlagChange(declaration.Key, after.Effective(declaration.Key), isReset);
        var afterIssues = await rules.RunAsync(after, change, configuration.Configuration, cancellationToken).ConfigureAwait(false);
        if (afterIssues.Any(i => i.IsError))
        {
            var beforeErrors = (await rules.RunAsync(state, null, configuration.Configuration, cancellationToken).ConfigureAwait(false))
                .Where(i => i.IsError).Select(i => (i.Key, i.Message)).ToHashSet();
            var newErrors = afterIssues.Where(i => i.IsError && !beforeErrors.Contains((i.Key, i.Message))).Select(i => i.Message).Distinct().ToArray();
            if (newErrors.Length > 0)
            {
                return FlagChangeResult.Of(FlagChangeStatus.Refused, newErrors);
            }
        }

        var warnings = afterIssues.Where(i => !i.IsError).Select(i => i.Message).Distinct().ToArray();
        if (warnings.Length > 0 && !confirmWarnings)
        {
            return FlagChangeResult.Of(FlagChangeStatus.NeedsConfirmation, warnings);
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

        if (!await writer.WriteAsync(new FlagWrite(declaration, value, stored?.Key, versions, trimmed, entry), cancellationToken).ConfigureAwait(false))
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed a feature flag. The list was loaded again.");
        }

        // The change is committed. A failed refresh here must not show an error for a saved change:
        // the poller applies it at the next interval.
        try
        {
            await poller.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogRefreshAfterCommitFailed(logger, ex.GetType().Name);
        }

        return FlagChangeResult.Of(FlagChangeStatus.Saved);
    }

    // Q10: removes the row of a key that no declaration names. It is not in the configuration (the
    // provider holds declared keys only), so no rule or options check applies; the lock and the
    // version set check of the writer still apply.
    private async Task<FlagChangeResult> ResetUndeclaredAsync(string key, int? expectedVersion, string reason, CancellationToken cancellationToken)
    {
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, $"A reason of 1 to {ReasonMaxLength} characters is required.");
        }

        var rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var stored = rows.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));
        if (stored is null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.NotFound, "The key is not declared.");
        }

        if (stored.Version != expectedVersion)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed this value.");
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
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed a feature flag. The list was loaded again.");
        }

        return FlagChangeResult.Of(FlagChangeStatus.Saved);
    }

    // Plan 4.5: bind the section of each live options type that the key touches from a candidate
    // configuration (the host configuration, then the declared keys as they are after the change) and
    // run the validators of the type.
    private List<string> ValidateOptions(string key, FlagsState after)
    {
        var failures = new List<string>();
        var bindings = settings.LiveOptions.Where(b => b.Covers(key)).ToList();
        if (bindings.Count == 0)
        {
            return failures;
        }

        var candidate = new ConfigurationBuilder()
            .AddConfiguration(configuration.Configuration, shouldDisposeConfiguration: false)
            .AddInMemoryCollection(after.ConfigurationValues())
            .Build();
        try
        {
            foreach (var binding in bindings)
            {
                failures.AddRange(binding.Validate(services, candidate));
            }
        }
        finally
        {
            (candidate as IDisposable)?.Dispose();
        }

        return failures;
    }

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "AdminKit feature flags: the change is saved, but the refresh after the commit failed ({Exception}). The next poll applies it.")]
    private static partial void LogRefreshAfterCommitFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 40, Level = LogLevel.Warning, Message = "AdminKit feature flags: the list cannot read the overrides ({Exception}).")]
    private static partial void LogListReadFailed(ILogger logger, string exception);
}
