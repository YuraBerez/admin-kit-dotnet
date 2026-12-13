using AdminKit.Data;

namespace AdminKit.Tests.Shell;

/// <summary>The dashboard layout of one admin in memory, with the same keep-and-replace rule as the real service.</summary>
internal sealed class FakeDashboardPreferences : IAdminDashboardPreferences
{
    public List<AdminDashboardPreference> Rows { get; } = [];

    public int Saves { get; private set; }

    public Task<IReadOnlyList<AdminDashboardPreference>> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AdminDashboardPreference>>([.. Rows]);

    public Task SaveAsync(IReadOnlyList<(string WidgetId, bool Hidden)> ordered, CancellationToken cancellationToken = default)
    {
        Saves++;
        var ids = ordered.Select(o => o.WidgetId).ToHashSet(StringComparer.Ordinal);
        Rows.RemoveAll(r => ids.Contains(r.WidgetId));
        Rows.AddRange(ordered.Select((o, i) => new AdminDashboardPreference { AdminId = Guid.Empty, WidgetId = o.WidgetId, Hidden = o.Hidden, Position = i }));
        return Task.CompletedTask;
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        Rows.Clear();
        return Task.CompletedTask;
    }
}
