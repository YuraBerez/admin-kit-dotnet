using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>
/// The start check of the StoreBilling tables (B7; docs/plans/subscriptions.md, section 4). The
/// host owns these tables and their migrations, so B5 (the services are registered) does not show
/// a forgotten migration: without this check the subscriptions tab and the widgets fail at run
/// time. It reads one empty page of each table that the admin reads (manual grants, store grants
/// and, when the store gives the statistics queries, the event history) and LOGS an error when a
/// read fails. It never stops the host.
/// </summary>
/// <remarks>
/// It runs in <see cref="StartedAsync"/>, after every <c>StartAsync</c>: a host that applies its
/// migrations in <c>IHostedService.StartAsync</c> has its tables before the check reads them. A
/// migration in <c>BackgroundService.ExecuteAsync</c> may not: <c>StartedAsync</c> does not wait for
/// it, so the check can run first. Stopping the host there would break a host that starts on 1.1.0
/// (1.x compatibility), so the check only logs; the admin shows a fixed error text until the tables
/// exist.
/// </remarks>
internal sealed partial class BillingSchemaCheck(IServiceScopeFactory scopes, BillingSettings settings, TimeProvider time, ILogger<BillingSchemaCheck> logger) : IHostedLifecycleService
{
    /// <summary>The ID of the probe subject. No grant has it; the reads return empty pages.</summary>
    internal const string ProbeSubjectId = "adminkit-start-check";

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            if (services.GetService<IEntitlementStore>() is not { } store)
            {
                // B5 reports the missing store.
                return;
            }

            var subject = new EntitlementSubject(settings.SubjectTypes.Values.FirstOrDefault() ?? "user", ProbeSubjectId);
            var now = time.GetUtcNow();
            try
            {
                await store.ListManualGrantsAsync(subject, 0, 1, cancellationToken).ConfigureAwait(false);
                await store.ListStoreGrantsAsync(subject, 0, 1, cancellationToken).ConfigureAwait(false);
                if (services.GetService<ISubscriptionStatisticsQueries>() is { } statistics)
                {
                    await statistics.GetPeriodStatisticsAsync(
                        new PeriodStatisticsQuery { From = now.AddMinutes(-1), To = now, Now = now, Environments = StoreEnvironments.Production },
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogTablesUnreadable(logger, ex.GetType().Name, ex.Message, ex);
            }
        }
    }

    [LoggerMessage(EventId = 1214, Level = LogLevel.Error, Message =
        "AddStoreBilling: the StoreBilling tables cannot be read ({ExceptionType}: {Reason}). The subscriptions tab and the billing widgets fail until they exist. " +
        "Create them with the host's migrations (the entitlements model of the store package in the host's DbContext, then a migration), and check that the runtime role can read them. " +
        "A migration that runs in BackgroundService.ExecuteAsync may finish after this check; then this message is not a problem.")]
    private static partial void LogTablesUnreadable(ILogger logger, string exceptionType, string reason, Exception exception);

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
