using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.FeatureFlags;

/// <summary>One write of an override, as the service decided it.</summary>
/// <param name="Declaration">The declared key, or null when the row of a key that is not declared is removed.</param>
/// <param name="Value">The new canonical value, or null for a reset (delete the row).</param>
/// <param name="StoredKey">The key of the existing row, or null when there is no row.</param>
/// <param name="Versions">The (key, version) set of the fresh read that the checks used.</param>
/// <param name="Reason">The reason of the admin.</param>
/// <param name="Audit">The audit entry of the change.</param>
/// <param name="Kind"><c>declared</c> or <c>dynamic</c>.</param>
/// <param name="Schema">The stored schema JSON of a dynamic key, or null for a declared key.</param>
internal sealed record FlagWrite(
    FlagDeclaration? Declaration,
    string? Value,
    string? StoredKey,
    IReadOnlyDictionary<string, int> Versions,
    string Reason,
    AdminAuditEntry Audit,
    string Kind = AdminFeatureFlagOverride.DeclaredKind,
    string? Schema = null);

/// <summary>The write of the service; a seam so that the page tests need no database.</summary>
internal interface IFlagWriter
{
    /// <returns>True when the change is saved; false for a conflict.</returns>
    Task<bool> WriteAsync(FlagWrite write, CancellationToken cancellationToken);
}

/// <summary>
/// Writes an override and its audit entry in one unit of work (plan 7). It takes
/// <see cref="AdminLock.FeatureFlags"/> and reads the versions of all rows again: when any row changed
/// since the read that the rules used, nothing is written (write skew, plan 7 "Why the lock").
/// </summary>
internal sealed class FlagsWriter(
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    IAdminAuditLog audit,
    IAdminContext admin,
    TimeProvider time) : IFlagWriter
{
    private const string NeedsDeclaration = "A write of a value needs a declaration.";

    /// <returns>True when the change is saved; false for a conflict.</returns>
    public async Task<bool> WriteAsync(FlagWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        try
        {
            return await unitOfWork.ExecuteAsync(ct => WriteInUnitAsync(write, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        catch (DbUpdateException ex) when (AdminDbErrors.Classify(ex) == AdminDbError.Unique)
        {
            return false;
        }
    }

    private async Task<bool> WriteInUnitAsync(FlagWrite write, CancellationToken cancellationToken)
    {
        var context = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await context.Dialect.LockTransactionAsync(context, AdminLock.FeatureFlags, cancellationToken).ConfigureAwait(false);
            var now = await context.FeatureFlagOverrides.AsNoTracking()
                .Select(f => new { f.Key, f.Version })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (now.Count != write.Versions.Count
                || now.Any(r => !write.Versions.TryGetValue(r.Key, out var version) || version != r.Version))
            {
                return false;
            }

            var row = write.StoredKey is null
                ? null
                : await context.FeatureFlagOverrides.SingleOrDefaultAsync(f => f.Key == write.StoredKey, cancellationToken).ConfigureAwait(false);
            if (write.Value is null)
            {
                if (row is null)
                {
                    return false;
                }

                context.FeatureFlagOverrides.Remove(row);
            }
            else if (row is null)
            {
                var declaration = write.Declaration ?? throw new InvalidOperationException(NeedsDeclaration);
                context.FeatureFlagOverrides.Add(new AdminFeatureFlagOverride
                {
                    Key = declaration.Key,
                    Kind = write.Kind,
                    ValueSchema = write.Schema,
                    ValueType = FlagValues.StoredName(declaration.Type),
                    Value = write.Value,
                    Reason = write.Reason,
                    UpdatedAt = time.GetUtcNow(),
                    UpdatedBy = admin.Actor.Id,
                    Version = 1,
                });
            }
            else
            {
                var declaration = write.Declaration ?? throw new InvalidOperationException(NeedsDeclaration);
                row.Kind = write.Kind;
                row.ValueSchema = write.Schema;
                row.ValueType = FlagValues.StoredName(declaration.Type);
                row.Value = write.Value;
                row.Reason = write.Reason;
                row.UpdatedAt = time.GetUtcNow();
                row.UpdatedBy = admin.Actor.Id;
                row.Version++;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await audit.WriteAsync(write.Audit, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }
}
