using AdminKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit;

/// <summary>Runs the availability checks of one widget, one after the other, each with a time limit.</summary>
internal static partial class AdminWidgetAvailabilityRunner
{
    /// <summary>The time limit of one check.</summary>
    public static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(2);

    /// <summary>
    /// A scope for the checks of one dashboard load. A new scope has no admin, and a check that reads a store checks
    /// the permission of the admin, so the scope gets the admin of <paramref name="circuit"/>.
    /// </summary>
    internal static AsyncServiceScope CreateScope(IServiceProvider services, AdminContext circuit)
    {
        var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminContext>().CopyFrom(circuit);
        return scope;
    }

    /// <summary>
    /// True when every check of the widget says so. A check that throws or runs past <paramref name="limit"/> hides the
    /// widget and is logged. A cancellation of <paramref name="pageToken"/> is not logged: it throws
    /// <see cref="OperationCanceledException"/> to the caller.
    /// </summary>
    public static async Task<bool> RunAsync(
        IEnumerable<IAdminWidgetAvailability> checks,
        string widgetId,
        IServiceProvider scope,
        TimeSpan limit,
        ILogger log,
        CancellationToken pageToken)
    {
        foreach (var check in checks.Where(c => string.Equals(c.WidgetId, widgetId, StringComparison.Ordinal)))
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
            linked.CancelAfter(limit);
            try
            {
                // WaitAsync also bounds a check that ignores its token.
                if (!await check.IsAvailableAsync(scope, linked.Token).AsTask().WaitAsync(limit, pageToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
            catch (OperationCanceledException) when (pageToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is OperationCanceledException or TimeoutException && !pageToken.IsCancellationRequested)
            {
                LogTimeout(log, widgetId, (int)limit.TotalMilliseconds);
                return false;
            }
            catch (Exception error)
            {
                LogFailed(log, widgetId, error);
                return false;
            }
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The availability check of the widget {WidgetId} took longer than {LimitMs} ms. The widget is hidden.")]
    private static partial void LogTimeout(ILogger logger, string widgetId, int limitMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "The availability check of the widget {WidgetId} failed. The widget is hidden.")]
    private static partial void LogFailed(ILogger logger, string widgetId, Exception exception);
}
