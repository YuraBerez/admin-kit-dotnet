using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AdminKit.FeatureFlags;

/// <summary>
/// Reads the overrides on start and then every <see cref="FlagsSettings.ReloadInterval"/>, and sets
/// them into <see cref="FlagsConfigurationProvider"/> (plan 4.3). The reload token fires only when the
/// data changes. A read error keeps the last data. One budget covers the pool wait, the connection open
/// and the query, so a change applies within the interval plus the budget (plan 4.4).
/// </summary>
internal sealed partial class FlagsPoller(
    FlagsSettings settings,
    IFlagRowReader reader,
    FlagsConfigurationProvider provider,
    FlagsConfiguration configuration,
    FlagsStartCheck startCheck,
    TimeProvider time,
    ILogger<FlagsPoller> logger) : IHostedLifecycleService, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _stop;
    private Task? _loop;
    private bool _failing;
    private string _ignored = string.Empty;

    /// <summary>The offset of the first poll after the start; random so that replicas do not poll together.</summary>
    internal Func<TimeSpan> FirstPollOffset { get; set; } = () => settings.ReloadInterval * Random.Shared.NextDouble();

    /// <summary>The rows of the last good read, split into valid and ignored rows; null before it.</summary>
    public FlagsSnapshot? Last { get; private set; }

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        startCheck.ThrowIfInvalid();
        if (!await RefreshAsync(cancellationToken).ConfigureAwait(false) && settings.RequireInitialLoad)
        {
            throw new InvalidOperationException(
                "AdminKit feature flags: the first read of the overrides failed and RequireInitialLoad is true. See the log for the cause.");
        }

        _stop = new CancellationTokenSource();
        _loop = RunAsync(_stop.Token);
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        if (_stop is null || _loop is null)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        // A host can dispose the poller twice (it is a singleton and a hosted service), so it ends once.
        await StoppingAsync(CancellationToken.None).ConfigureAwait(false);
        Interlocked.Exchange(ref _stop, null)?.Dispose();
        _gate.Dispose();
    }

    /// <summary>Reads the overrides now. The service calls it after a commit, so the own process applies a change at once.</summary>
    /// <returns>True when the read succeeded.</returns>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<FlagRow> rows;
            using (var budget = new CancellationTokenSource(settings.ReadBudget, time))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token))
            {
                try
                {
                    // WaitAsync ends the wait at the budget also when a driver does not honor the token.
                    rows = await reader.ReadAsync(linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not OutOfMemoryException)
                {
                    Failed(ex, budget.IsCancellationRequested);
                    return false;
                }
            }

            var snapshot = FlagsSnapshot.Create(settings, rows, Shadows);
            ReportIgnored(snapshot);
            if (_failing)
            {
                _failing = false;
                LogRecovered(logger);
            }

            Last = snapshot;
            try
            {
                if (provider.Set(snapshot.Values))
                {
                    LogApplied(logger, snapshot.Values.Count);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The new data is set; a reload listener of the host (an options validation, an
                // OnChange callback) failed. That is the host's error, not a failed read: keep polling.
                LogListenerFailed(logger, ex.GetType().Name);
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Applies a change that is committed. A failed refresh here must not show an error for a saved change:
    /// the poller applies it at the next interval.
    /// </summary>
    public async Task ApplyCommittedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogRefreshAfterCommitFailed(logger, ex.GetType().Name);
        }
    }

    // A dynamic key never wins against the configuration of the deploy (plan 3.4).
    private bool Shadows(string key) => settings.Dynamic is { } dynamic && configuration.LowerShadows(key, dynamic.Prefix);

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(FirstPollOffset(), time, cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(settings.ReloadInterval, time);
            do
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host stops.
        }
    }

    // One poll of the loop. No exception ends the loop: it is logged (the type only, never a value)
    // and the next tick polls again.
    private async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            LogPollFailed(logger, ex.GetType().Name);
        }
    }

    private void Failed(Exception exception, bool timedOut)
    {
        var cause = timedOut ? "TimeoutException" : exception.GetType().Name;
        if (_failing)
        {
            LogStillFailing(logger, cause);
            return;
        }

        _failing = true;
        LogFailed(logger, cause, settings.ReadBudget.TotalSeconds);
    }

    // The key and the cause, never the value. Logged once for each change of the ignored set.
    private void ReportIgnored(FlagsSnapshot snapshot)
    {
        var ignored = string.Join(", ", snapshot.Ignored.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} ({p.Value.Cause})"));
        if (ignored != _ignored)
        {
            _ignored = ignored;
            if (ignored.Length > 0)
            {
                LogIgnored(logger, ignored);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "AdminKit feature flags: the overrides cannot be read ({Cause}; budget {Seconds} s). The last values stay until a read succeeds.")]
    private static partial void LogFailed(ILogger logger, string cause, double seconds);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "AdminKit feature flags: the overrides still cannot be read ({Cause}).")]
    private static partial void LogStillFailing(ILogger logger, string cause);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "AdminKit feature flags: the overrides can be read again.")]
    private static partial void LogRecovered(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "AdminKit feature flags: these override rows are ignored: {Keys}.")]
    private static partial void LogIgnored(ILogger logger, string keys);

    [LoggerMessage(EventId = 6, Level = LogLevel.Error, Message = "AdminKit feature flags: a configuration reload listener failed ({Exception}). The overrides are applied; the poll goes on.")]
    private static partial void LogListenerFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "AdminKit feature flags: a poll failed ({Exception}). The next poll runs at the next interval.")]
    private static partial void LogPollFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "AdminKit feature flags: the change is saved, but the refresh after the commit failed ({Exception}). The next poll applies it.")]
    private static partial void LogRefreshAfterCommitFailed(ILogger logger, string exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "AdminKit feature flags: {Count} overrides apply now.")]
    private static partial void LogApplied(ILogger logger, int count);
}
