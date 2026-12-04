using AdminKit.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Hosting;

/// <summary>
/// Start check (T12): with <see cref="AdminKitOptions.AllowNetworks"/> on, forwarded headers that
/// trust <c>X-Forwarded-For</c> from every source let a client fake its address and pass the
/// allowlist. It reads the registered <see cref="ForwardedHeadersOptions"/>; options given inline
/// to <c>UseForwardedHeaders(new ForwardedHeadersOptions { ... })</c> are not visible to it.
/// </summary>
internal sealed partial class AdminKitForwardedHeadersCheck(
    AdminAccessFilter filter,
    IOptions<ForwardedHeadersOptions> forwarded,
    ILogger<AdminKitForwardedHeadersCheck> logger) : IHostedService
{
    public static bool TrustsEverySource(ForwardedHeadersOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedFor)
            && options.KnownProxies.Count == 0
            && options.KnownIPNetworks.Count == 0;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (filter.HasNetworks && TrustsEverySource(forwarded.Value))
        {
            LogTrustsEverySource(logger);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 25, Level = LogLevel.Warning, Message = "AdminKit: AllowNetworks is set, and the forwarded headers options trust X-Forwarded-For from every source (KnownProxies and KnownIPNetworks are empty). A client can fake its address and pass the allowlist. Set KnownProxies or KnownIPNetworks to your own proxies.")]
    private static partial void LogTrustsEverySource(ILogger logger);
}
