namespace AdminKit;

/// <summary>Hides the health widget when the host did not register health checks.</summary>
internal sealed class AdminHealthAvailability(string widgetId) : IAdminWidgetAvailability
{
    public string WidgetId => widgetId;

    public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AdminHealthReader.IsAvailable(services));
}
