using AdminKit.Data;

namespace AdminKit.FeatureFlags;

/// <summary>Why a row does not go into the configuration (plan 4.3).</summary>
internal enum FlagIgnoreCause
{
    /// <summary>No declaration has the key (a removed declaration, or a row written to the table directly).</summary>
    NotDeclared,

    /// <summary>The stored type is not the declared type.</summary>
    TypeChanged,

    /// <summary>The value, or the stored schema, fails a check.</summary>
    ValueNotValid,

    /// <summary>A dynamic key, and dynamic keys are not on.</summary>
    DynamicKeysOff,

    /// <summary>A dynamic key that a declared key or a configuration value now shadows (plan 3.4).</summary>
    Shadows,

    /// <summary>A dynamic key that is the parent of another dynamic key (one key cannot be a value and a section).</summary>
    Conflicts,

    /// <summary>Two dynamic rows have keys that differ only in case (a direct write); every one of them is ignored.</summary>
    Duplicate,
}

/// <summary>A dynamic row under the prefix: valid (<see cref="Ignored"/> is null) or ignored with its cause.</summary>
/// <param name="Row">The stored row.</param>
/// <param name="Schema">The parsed schema, or null when the stored schema is not valid.</param>
/// <param name="Ignored">Why the row is ignored, or null.</param>
internal sealed record FlagDynamicRow(FlagRow Row, DynamicSchema? Schema, FlagIgnoreCause? Ignored)
{
    /// <summary>The declaration that the checks use, or null when the schema is not valid.</summary>
    public FlagDeclaration? Declaration => Schema?.ToDeclaration(Row.Key);
}

/// <summary>The rows split into the valid overrides and the ignored rows (plan 4.3).</summary>
internal sealed class FlagsSnapshot
{
    private FlagsSnapshot(
        Dictionary<string, FlagRow> valid,
        Dictionary<string, (FlagRow Row, FlagIgnoreCause Cause)> ignored,
        List<FlagDynamicRow> dynamicRows)
    {
        Valid = valid;
        Ignored = ignored;
        DynamicRows = dynamicRows;
        Values = valid.ToDictionary(p => p.Key, p => p.Value.Value, StringComparer.OrdinalIgnoreCase);
        Dynamic = dynamicRows.Where(r => r.Ignored is null).ToDictionary(r => r.Row.Key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The valid rows by canonical key (declared keys and dynamic keys).</summary>
    public IReadOnlyDictionary<string, FlagRow> Valid { get; }

    /// <summary>The values of the valid rows by canonical key.</summary>
    public IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>The ignored rows by stored key.</summary>
    public IReadOnlyDictionary<string, (FlagRow Row, FlagIgnoreCause Cause)> Ignored { get; }

    /// <summary>The valid dynamic keys by full key.</summary>
    public IReadOnlyDictionary<string, FlagDynamicRow> Dynamic { get; }

    /// <summary>Every dynamic row under the prefix, valid or ignored, in key order.</summary>
    public IReadOnlyList<FlagDynamicRow> DynamicRows { get; }

    /// <summary>The bytes of the values of all dynamic rows (the quota, plan 3.4).</summary>
    public long DynamicBytes => DynamicRows.Sum(r => (long)System.Text.Encoding.UTF8.GetByteCount(r.Row.Value));

    /// <param name="settings">The declarations.</param>
    /// <param name="rows">The rows of the table.</param>
    /// <param name="shadows">True when a configuration value below the flags source shadows a dynamic key; null: no check.</param>
    public static FlagsSnapshot Create(FlagsSettings settings, IEnumerable<FlagRow> rows, Func<string, bool>? shadows = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rows);
        var valid = new Dictionary<string, FlagRow>(StringComparer.OrdinalIgnoreCase);
        var ignored = new Dictionary<string, (FlagRow, FlagIgnoreCause)>(StringComparer.Ordinal);
        var dynamicRows = new List<FlagDynamicRow>();
        rows = [.. rows];

        // The key column is case-sensitive but IConfiguration is not. Rows that collide without case
        // would make one key two values, so none of them applies; the admin can still delete each.
        var duplicates = rows.Where(r => r.Kind == AdminFeatureFlagOverride.DynamicKind)
            .GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .SelectMany(g => g).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Kind == AdminFeatureFlagOverride.DynamicKind)
            {
                if (settings.Dynamic is null)
                {
                    ignored[row.Key] = (row, FlagIgnoreCause.DynamicKeysOff);
                }
                else if (!settings.Dynamic.IsUnder(row.Key))
                {
                    ignored[row.Key] = (row, FlagIgnoreCause.NotDeclared);
                }
                else if (duplicates.Contains(row.Key))
                {
                    var known = ClassifyDynamic(settings, row, shadows);
                    dynamicRows.Add(known with { Ignored = FlagIgnoreCause.Duplicate });
                }
                else
                {
                    dynamicRows.Add(ClassifyDynamic(settings, row, shadows));
                }
            }
            else if (settings.Find(row.Key) is not { } declaration)
            {
                ignored[row.Key] = (row, FlagIgnoreCause.NotDeclared);
            }
            else if (!string.Equals(row.ValueType, FlagValues.StoredName(declaration.Type), StringComparison.Ordinal))
            {
                ignored[row.Key] = (row, FlagIgnoreCause.TypeChanged);
            }
            else if (!FlagValues.IsValidStored(declaration, row.ValueType, row.Value))
            {
                ignored[row.Key] = (row, FlagIgnoreCause.ValueNotValid);
            }
            else
            {
                valid[declaration.Key] = row;
            }
        }

        // A parent that has a child cannot also be a value: the parent is ignored, the children apply.
        var keys = dynamicRows.Where(r => r.Ignored is null).Select(r => r.Row.Key).ToList();
        for (var i = 0; i < dynamicRows.Count; i++)
        {
            var key = dynamicRows[i].Row.Key;
            if (dynamicRows[i].Ignored is null && keys.Any(k => k.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)))
            {
                dynamicRows[i] = dynamicRows[i] with { Ignored = FlagIgnoreCause.Conflicts };
            }
        }

        dynamicRows.Sort((a, b) => string.Compare(a.Row.Key, b.Row.Key, StringComparison.OrdinalIgnoreCase) is var c and not 0 ? c : string.CompareOrdinal(a.Row.Key, b.Row.Key));
        foreach (var dynamicRow in dynamicRows)
        {
            if (dynamicRow.Ignored is { } cause)
            {
                ignored[dynamicRow.Row.Key] = (dynamicRow.Row, cause);
            }
            else
            {
                valid[dynamicRow.Row.Key] = dynamicRow.Row;
            }
        }

        return new FlagsSnapshot(valid, ignored, dynamicRows);
    }

    // The checks of plan 3.4 and 4.3 for a dynamic row: its schema, its name, no shadow of a declared
    // key or of the configuration, and a value that passes its own schema.
    private static FlagDynamicRow ClassifyDynamic(FlagsSettings settings, FlagRow row, Func<string, bool>? shadows)
    {
        var dynamicSettings = settings.Dynamic!;
        if (!DynamicSchema.TryParse(row.ValueSchema, out var schema))
        {
            return new FlagDynamicRow(row, null, FlagIgnoreCause.ValueNotValid);
        }

        FlagIgnoreCause? cause = null;
        var declaration = schema.ToDeclaration(row.Key);
        if (!string.Equals(row.ValueType, FlagValues.StoredName(schema.Type), StringComparison.Ordinal)
            || DynamicKeyNames.Problem(dynamicSettings, dynamicSettings.NameOf(row.Key)) is not null)
        {
            cause = FlagIgnoreCause.ValueNotValid;
        }
        else if (settings.Find(row.Key) is not null || (shadows?.Invoke(row.Key) ?? false))
        {
            cause = FlagIgnoreCause.Shadows;
        }
        else if (!FlagValues.IsValidStored(declaration, row.ValueType, row.Value))
        {
            cause = FlagIgnoreCause.ValueNotValid;
        }

        return new FlagDynamicRow(row, schema, cause);
    }
}
