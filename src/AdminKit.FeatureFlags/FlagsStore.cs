using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.FeatureFlags;

/// <summary>A row of the override table as the flags code reads it.</summary>
internal sealed record FlagRow(string Key, string Kind, string ValueType, string Value, int Version, string UpdatedBy, DateTimeOffset UpdatedAt);

/// <summary>Reads all override rows. A missing table (no migration yet) gives no rows.</summary>
internal interface IFlagRowReader
{
    Task<IReadOnlyList<FlagRow>> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>The reads of the override table, outside a unit of work, without tracking.</summary>
internal sealed class FlagsStore(AdminDbContextFactory contexts) : IFlagRowReader
{
    public async Task<IReadOnlyList<FlagRow>> ReadAsync(CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>All rows through <paramref name="context"/> (also inside a unit of work).</summary>
    public static async Task<IReadOnlyList<FlagRow>> ReadAsync(AdminKitDbContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            return await context.FeatureFlagOverrides.AsNoTracking()
                .Select(f => new FlagRow(f.Key, f.Kind, f.ValueType, f.Value, f.Version, f.UpdatedBy, f.UpdatedAt))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (AdminDbErrors.IsMissingTable(ex))
        {
            return [];
        }
    }
}

/// <summary>Why a row does not go into the configuration (plan 4.3).</summary>
internal enum FlagIgnoreCause
{
    /// <summary>No declaration has the key (a removed declaration, or a row written to the table directly).</summary>
    NotDeclared,

    /// <summary>The stored type is not the declared type.</summary>
    TypeChanged,

    /// <summary>The value fails a declared check.</summary>
    ValueNotValid,

    /// <summary>A dynamic key, and dynamic keys are not on.</summary>
    DynamicKeysOff,
}

/// <summary>The rows split into the valid overrides and the ignored rows (plan 4.3).</summary>
internal sealed class FlagsSnapshot
{
    private FlagsSnapshot(Dictionary<string, FlagRow> valid, Dictionary<string, (FlagRow Row, FlagIgnoreCause Cause)> ignored)
    {
        Valid = valid;
        Ignored = ignored;
        Values = valid.ToDictionary(p => p.Key, p => p.Value.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The valid rows by canonical (declared) key.</summary>
    public IReadOnlyDictionary<string, FlagRow> Valid { get; }

    /// <summary>The values of the valid rows by canonical key.</summary>
    public IReadOnlyDictionary<string, string> Values { get; }

    /// <summary>The ignored rows by stored key.</summary>
    public IReadOnlyDictionary<string, (FlagRow Row, FlagIgnoreCause Cause)> Ignored { get; }

    public static FlagsSnapshot Create(FlagsSettings settings, IEnumerable<FlagRow> rows)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rows);
        var valid = new Dictionary<string, FlagRow>(StringComparer.OrdinalIgnoreCase);
        var ignored = new Dictionary<string, (FlagRow, FlagIgnoreCause)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Kind != AdminFeatureFlagOverride.DeclaredKind)
            {
                ignored[row.Key] = (row, FlagIgnoreCause.DynamicKeysOff);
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

        return new FlagsSnapshot(valid, ignored);
    }
}
