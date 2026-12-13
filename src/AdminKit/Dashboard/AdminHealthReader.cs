using AdminKit.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AdminKit;

/// <summary>One health check in a <see cref="AdminHealthSnapshot"/>. There is no exception text: only what the check reports.</summary>
internal sealed record AdminHealthEntry(string Name, HealthStatus Status, TimeSpan Duration, string? Description);

/// <summary>The result of the health checks of the host.</summary>
internal sealed record AdminHealthSnapshot(HealthStatus Status, TimeSpan Duration, IReadOnlyList<AdminHealthEntry> Entries);

/// <summary>
/// Runs the health checks of the host (<see cref="HealthCheckService"/>) for the health widget of the
/// dashboard. The widget shows only when the host registered the health checks. The result is kept
/// for a short time in <see cref="AdminWidgetCache"/>, and a check that does not end in
/// <see cref="Timeout"/> is an error, so a slow check does not hold the widget for long.
/// </summary>
internal sealed class AdminHealthReader(IServiceProvider services, IAdminAuthorization authorization, AdminWidgetCache cache)
{
    /// <summary>The permission of the widget.</summary>
    public const string Permission = AdminKitPermissions.SystemHealth;

    /// <summary>The longest wait for the health checks.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>True when the host registered <see cref="HealthCheckService"/>.</summary>
    public static bool IsAvailable(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService<HealthCheckService>() is not null;
    }

    /// <summary>Checks the permission, then returns the cached result or runs the checks.</summary>
    /// <exception cref="AdminForbiddenException">The admin does not have the permission.</exception>
    /// <exception cref="InvalidOperationException">The host has no health checks.</exception>
    /// <exception cref="TimeoutException">The checks did not end in <see cref="Timeout"/>.</exception>
    public async Task<AdminHealthSnapshot> ReadAsync(string widgetId, CancellationToken cancellationToken = default)
    {
        // The permission check comes first: the cache has no admin in its key.
        await authorization.EnsurePermissionAsync(Permission, cancellationToken).ConfigureAwait(false);
        var service = services.GetService<HealthCheckService>() ?? throw new InvalidOperationException("The host has no health checks.");
        return await cache.GetOrAddAsync(widgetId, "health", ct => RunAsync(service, ct), cancellationToken).ConfigureAwait(false);
    }

    private async Task<AdminHealthSnapshot> RunAsync(HealthCheckService service, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        HealthReport report;
        try
        {
            // WaitAsync also stops the wait for a check that ignores its token.
            report = await service.CheckHealthAsync(cts.Token).WaitAsync(Timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The health checks did not end in time.");
        }

        var entries = report.Entries
            .OrderBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => new AdminHealthEntry(e.Key, e.Value.Status, e.Value.Duration, Shorten(e.Value.Description)))
            .ToList();
        return new AdminHealthSnapshot(report.Status, report.TotalDuration, entries);
    }

    private static string? Shorten(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Length <= 200 ? description : description[..200] + "…";
}
