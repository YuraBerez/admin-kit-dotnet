using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.FeatureFlags;

/// <summary>A row of the override table as the flags code reads it.</summary>
internal sealed record FlagRow(string Key, string Kind, string ValueType, string Value, int Version, string UpdatedBy, DateTimeOffset UpdatedAt, string? ValueSchema = null);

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
                .Select(f => new FlagRow(f.Key, f.Kind, f.ValueType, f.Value, f.Version, f.UpdatedBy, f.UpdatedAt, f.ValueSchema))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (AdminDbErrors.IsMissingTable(ex))
        {
            return [];
        }
    }
}
