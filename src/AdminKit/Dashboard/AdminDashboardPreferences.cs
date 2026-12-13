using AdminKit.Data;
using AdminKit.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AdminKit;

/// <summary>The own dashboard layout of the signed-in admin (ADR-0017). It never reads or writes the layout of another admin.</summary>
internal interface IAdminDashboardPreferences
{
    /// <summary>The stored rows of the signed-in admin.</summary>
    Task<IReadOnlyList<AdminDashboardPreference>> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the order and the hidden state of the widgets in <paramref name="ordered"/>, in one commit.
    /// Rows of other widgets stay, except rows of IDs that no widget has.
    /// </summary>
    Task SaveAsync(IReadOnlyList<(string WidgetId, bool Hidden)> ordered, CancellationToken cancellationToken = default);

    /// <summary>Deletes every row of the signed-in admin, so the host layout shows again.</summary>
    Task ResetAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc />
internal sealed partial class AdminDashboardPreferences(
    IAdminContext context,
    AdminUnitOfWork unitOfWork,
    AdminDbContextFactory contexts,
    AdminModuleCatalog catalog,
    TimeProvider time,
    ILogger<AdminDashboardPreferences> logger) : IAdminDashboardPreferences
{
    public async Task<IReadOnlyList<AdminDashboardPreference>> LoadAsync(CancellationToken cancellationToken = default)
    {
        // An actor that is no admin has no layout. This is no read failure, so it stays out of the try.
        if (TryAdminId() is not { } adminId)
        {
            return [];
        }

        try
        {
            var db = await contexts.CreateAsync(cancellationToken).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                return await db.DashboardPreferences.AsNoTracking().Where(p => p.AdminId == adminId).ToListAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // The layout is a view setting: a failed read shows the host layout, not an error page.
            LogLoadFailed(logger, ex);
            return [];
        }
    }

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "The dashboard layout of the admin could not be read. The host layout shows.")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);

    public Task SaveAsync(IReadOnlyList<(string WidgetId, bool Hidden)> ordered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var adminId = AdminId();
        var known = catalog.Widgets.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        var mine = ordered.Where(o => known.Contains(o.WidgetId)).DistinctBy(o => o.WidgetId, StringComparer.Ordinal).ToList();
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                var rows = await db.DashboardPreferences.Where(p => p.AdminId == adminId).ToListAsync(ct).ConfigureAwait(false);
                var now = time.GetUtcNow();

                // Rows of widgets that the admin did not see in edit mode (a lost permission, a host
                // switch) stay, so the state comes back with the widget. Rows of unknown IDs go.
                db.DashboardPreferences.RemoveRange(rows.Where(r => !known.Contains(r.WidgetId)));
                for (var i = 0; i < mine.Count; i++)
                {
                    var (id, hidden) = mine[i];
                    var row = rows.Find(r => string.Equals(r.WidgetId, id, StringComparison.Ordinal));
                    if (row is null)
                    {
                        db.DashboardPreferences.Add(new AdminDashboardPreference { AdminId = adminId, WidgetId = id, Hidden = hidden, Position = i, UpdatedAt = now });
                        continue;
                    }

                    row.Hidden = hidden;
                    row.Position = i;
                    row.UpdatedAt = now;
                }

                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        var adminId = AdminId();
        return unitOfWork.ExecuteAsync(async ct =>
        {
            var db = await contexts.CreateAsync(ct).ConfigureAwait(false);
            await using (db.ConfigureAwait(false))
            {
                await db.DashboardPreferences.Where(p => p.AdminId == adminId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
    }

    // The ID comes from the context of the request, never from the UI.
    private Guid? TryAdminId() => context.Actor.Kind == AdminActorKind.Admin && Guid.TryParse(context.Actor.Id, out var id) ? id : null;

    private Guid AdminId() => TryAdminId() ?? throw new InvalidOperationException("The dashboard layout belongs to a signed-in admin.");
}
