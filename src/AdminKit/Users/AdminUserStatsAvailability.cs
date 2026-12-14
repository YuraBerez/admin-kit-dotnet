using AdminKit.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Users;

/// <summary>Hides a user widget when the store of its user type does not support every part the widget needs.</summary>
internal sealed class AdminUserStatsAvailability(string widgetId, AdminUserStatsWidget widget) : IAdminWidgetAvailability
{
    public string WidgetId => widgetId;

    public async ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        await services.GetRequiredService<AdminUserStatsReader>().IsAvailableAsync(widget, cancellationToken).ConfigureAwait(false);
}
