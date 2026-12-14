namespace AdminKit.StoreBilling;

/// <summary>Hides a billing widget when its data source is missing.</summary>
internal sealed class BillingWidgetAvailability(string widgetId, Func<IServiceProvider, bool> check) : IAdminWidgetAvailability
{
    public string WidgetId => widgetId;

    public ValueTask<bool> IsAvailableAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        ValueTask.FromResult(check(services));
}
