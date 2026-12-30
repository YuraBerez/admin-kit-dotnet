using System.Text;
using AdminKit.Data;

namespace AdminKit.FeatureFlags;

/// <summary>
/// Create, edit the schema of, and delete dynamic keys (plan 3.4). Each method checks
/// <c>flags.manage</c> first, reads the table fresh, checks, and writes through the same
/// <see cref="IFlagWriter"/> (lock, version set check, audit entry in the unit of work) as a set.
/// Setting the value of a dynamic key is <see cref="FlagsService.SetAsync(string, string?, int?, string?, bool, CancellationToken)"/>.
/// </summary>
internal sealed class DynamicKeysService(
    IAdminAuthorization authorization,
    FlagsSettings settings,
    IFlagRowReader reader,
    FlagsConfiguration configuration,
    FlagChecks checks,
    IFlagWriter writer,
    FlagsPoller poller)
{
    private const string NotOn = "Dynamic keys are not on.";
    private const string NoShadow = "A configuration value already uses this key.";

    /// <summary>The problem of a name as the admin types it, or null. The page gives the full keys that it shows.</summary>
    /// <summary>A test seam: runs after the checks, before the write (the write skew tests).</summary>
    internal Func<CancellationToken, Task>? BeforeWrite { get; set; }

    public async Task<string?> CheckNameAsync(string? name, IReadOnlyCollection<string> existingKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(existingKeys);
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        if (settings.Dynamic is not { } dynamic)
        {
            return NotOn;
        }

        return DynamicKeyNames.Problem(dynamic, name) ?? NameConflict(dynamic.FullKey(name!), existingKeys) ?? Shadow(dynamic.FullKey(name!));
    }

    public async Task<FlagChangeResult> CreateAsync(
        string? name,
        DynamicSchema schema,
        string? value,
        string? reason,
        bool confirmWarnings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        if (settings.Dynamic is not { } dynamic)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, NotOn);
        }

        if (Invalid(reason, out var trimmed) is { } reasonProblem)
        {
            return reasonProblem;
        }

        schema = schema.Normalized();
        if (DynamicKeyNames.Problem(dynamic, name) is { } nameProblem)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, nameProblem);
        }

        if (schema.Problems() is { Count: > 0 } schemaProblems)
        {
            return new FlagChangeResult(FlagChangeStatus.Invalid, schemaProblems);
        }

        var fullKey = dynamic.FullKey(name!);
        var declaration = schema.ToDeclaration(fullKey);
        if (!FlagValues.TryParse(declaration, value, out var canonical, out var valueError))
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, valueError!);
        }

        var rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = FlagsSnapshot.Create(settings, rows, Shadows);
        var quota = Quota(dynamic, snapshot, Encoding.UTF8.GetByteCount(canonical));
        if (quota is not null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, quota);
        }

        var problem = NameConflict(fullKey, rows.Where(r => r.Kind == AdminFeatureFlagOverride.DynamicKind).Select(r => r.Key).ToList()) ?? Shadow(fullKey);
        if (problem is not null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, problem);
        }

        var state = new FlagsState(settings, snapshot.Values, configuration.Lower);
        var after = state.With(fullKey, canonical);
        var outcome = await checks.RunAsync(state, after, fullKey, isReset: false, confirmWarnings, cancellationToken).ConfigureAwait(false);
        if (outcome.Stop is { } stop)
        {
            return stop;
        }

        var entry = new AdminAuditEntry(
            "flags.create",
            FlagsService.TargetType,
            fullKey,
            Before: null,
            After: new { value = canonical, schema = schema.ToAudit(), source = FlagSource.Override.ToString(), warnings = outcome.Warnings },
            Reason: trimmed);
        var write = new FlagWrite(declaration, canonical, null, Versions(rows), trimmed, entry, AdminFeatureFlagOverride.DynamicKind, schema.ToJson());
        return await CommitAsync(write, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FlagChangeResult> EditSchemaAsync(
        string key,
        DynamicSchema schema,
        int? expectedVersion,
        string? reason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        if (settings.Dynamic is null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, NotOn);
        }

        if (Invalid(reason, out var trimmed) is { } reasonProblem)
        {
            return reasonProblem;
        }

        schema = schema.Normalized();
        if (schema.Problems() is { Count: > 0 } schemaProblems)
        {
            return new FlagChangeResult(FlagChangeStatus.Invalid, schemaProblems);
        }

        var rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = FlagsSnapshot.Create(settings, rows, Shadows);
        if (!snapshot.Dynamic.TryGetValue(key ?? string.Empty, out var current) || current.Schema is not { } old)
        {
            return FlagChangeResult.Of(FlagChangeStatus.NotFound, "The key does not exist.");
        }

        if (current.Row.Version != expectedVersion)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed this value.");
        }

        if (schema.Type != old.Type)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, "The type of a key cannot change. Delete the key and create it again.");
        }

        var declaration = schema.ToDeclaration(current.Row.Key);
        if (!FlagValues.TryParse(declaration, current.Row.Value, out var canonical, out var valueError))
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, $"The current value does not pass the new limits. {valueError}");
        }

        var entry = new AdminAuditEntry(
            "flags.schema",
            FlagsService.TargetType,
            current.Row.Key,
            Before: new { schema = old.ToAudit() },
            After: new { schema = schema.ToAudit() },
            Reason: trimmed);
        var write = new FlagWrite(declaration, canonical, current.Row.Key, Versions(rows), trimmed, entry, AdminFeatureFlagOverride.DynamicKind, schema.ToJson());
        return await CommitAsync(write, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FlagChangeResult> DeleteAsync(
        string key,
        int? expectedVersion,
        string? reason,
        bool confirmWarnings,
        CancellationToken cancellationToken)
    {
        await authorization.EnsurePermissionAsync(FlagsPermissions.Manage, cancellationToken).ConfigureAwait(false);
        if (settings.Dynamic is null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Invalid, NotOn);
        }

        if (Invalid(reason, out var trimmed) is { } reasonProblem)
        {
            return reasonProblem;
        }

        var rows = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = FlagsSnapshot.Create(settings, rows, Shadows);
        var current = snapshot.DynamicRows.FirstOrDefault(r => string.Equals(r.Row.Key, key, StringComparison.Ordinal))
            ?? snapshot.DynamicRows.FirstOrDefault(r => string.Equals(r.Row.Key, key, StringComparison.OrdinalIgnoreCase));
        if (current is null)
        {
            return FlagChangeResult.Of(FlagChangeStatus.NotFound, "The key does not exist.");
        }

        if (current.Row.Version != expectedVersion)
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed this value.");
        }

        var warnings = Array.Empty<string>();
        if (current.Ignored is null)
        {
            // The key is in the configuration of the processes: options and rules see it go.
            var state = new FlagsState(settings, snapshot.Values, configuration.Lower);
            var outcome = await checks.RunAsync(state, state.With(current.Row.Key, null), current.Row.Key, isReset: true, confirmWarnings, cancellationToken).ConfigureAwait(false);
            if (outcome.Stop is { } stop)
            {
                return stop;
            }

            warnings = outcome.Warnings;
        }

        var entry = new AdminAuditEntry(
            "flags.delete",
            FlagsService.TargetType,
            current.Row.Key,
            Before: new { value = current.Row.Value, schema = current.Schema?.ToAudit(), source = current.Ignored is null ? FlagSource.Override.ToString() : "Ignored" },
            After: new { value = (string?)null, warnings },
            Reason: trimmed);
        var write = new FlagWrite(null, null, current.Row.Key, Versions(rows), trimmed, entry);
        return await CommitAsync(write, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FlagChangeResult> CommitAsync(FlagWrite write, CancellationToken cancellationToken)
    {
        if (BeforeWrite is { } hook)
        {
            await hook(cancellationToken).ConfigureAwait(false);
        }

        if (!await writer.WriteAsync(write, cancellationToken).ConfigureAwait(false))
        {
            return FlagChangeResult.Of(FlagChangeStatus.Conflict, "Another admin changed a feature flag. The list was loaded again.");
        }

        await poller.ApplyCommittedAsync(cancellationToken).ConfigureAwait(false);
        return FlagChangeResult.Of(FlagChangeStatus.Saved);
    }

    private static Dictionary<string, int> Versions(IReadOnlyList<FlagRow> rows) => rows.ToDictionary(r => r.Key, r => r.Version, StringComparer.Ordinal);

    private static FlagChangeResult? Invalid(string? reason, out string trimmed)
    {
        trimmed = reason?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > FlagsService.ReasonMaxLength
            ? FlagChangeResult.Of(FlagChangeStatus.Invalid, $"A reason of 1 to {FlagsService.ReasonMaxLength} characters is required.")
            : null;
    }

    private static string? Quota(DynamicKeySettings dynamic, FlagsSnapshot snapshot, int newBytes)
    {
        if (snapshot.DynamicRows.Count >= dynamic.MaxKeys)
        {
            return $"The limit of {dynamic.MaxKeys} keys is reached.";
        }

        return snapshot.DynamicBytes + newBytes > dynamic.MaxTotalBytes ? "The limit for the size of all values is reached." : null;
    }

    // One key cannot be a value and a section: refuse a key that is the parent or the child of another.
    private static string? NameConflict(string fullKey, IEnumerable<string> existingKeys)
    {
        foreach (var existing in existingKeys)
        {
            if (string.Equals(existing, fullKey, StringComparison.OrdinalIgnoreCase))
            {
                return "A key with this name already exists.";
            }

            if (DynamicKeySettings.Related(existing, fullKey))
            {
                return $"The key {existing} is a parent or a child of this key. One key cannot be a value and a section.";
            }
        }

        return null;
    }

    private string? Shadow(string fullKey) => Shadows(fullKey) ? NoShadow : null;

    private bool Shadows(string key) => settings.Dynamic is { } dynamic && configuration.LowerShadows(key, dynamic.Prefix);
}
