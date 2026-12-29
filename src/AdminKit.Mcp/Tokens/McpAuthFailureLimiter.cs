using System.Net;
using System.Threading.RateLimiting;
using AdminKit.Security;

namespace AdminKit.Mcp.Tokens;

/// <summary>
/// The failed authentications of one client address on the MCP endpoint (<c>RateLimits.FailedAuthenticationsPerMinute</c>):
/// a fixed window of one minute for each partition of <c>AdminSignInRateLimiter.PartitionKey</c> (an IPv4
/// address, an IPv6 /64), in process, for each instance. Only a failure takes a permit, so many valid calls
/// from one address pass. A database read for an uncached token first peeks: with no permit left it does
/// not read. The address is <c>RemoteIpAddress</c> after the host's <c>UseForwardedHeaders</c>.
/// <para>
/// The peek and the later take are not one atomic step: K parallel misses from one address can each read
/// the database once before any of them takes a permit. The extra reads are at most the number of requests
/// in flight from that address.
/// </para>
/// </summary>
internal sealed class McpAuthFailureLimiter : IDisposable
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly PartitionedRateLimiter<string> _limiter;

    public McpAuthFailureLimiter(AdminMcpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var permits = options.RateLimits.FailedAuthenticationsPerMinute;
        _limiter = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = Window, QueueLimit = 0, AutoReplenishment = true }));
    }

    public static string KeyOf(IPAddress? address) => AdminSignInRateLimiter.PartitionKey(address);

    /// <summary>True when the address has a permit left; takes none. Else <paramref name="retryAfter"/> is the wait.</summary>
    public bool CanTry(string key, out TimeSpan retryAfter) => Acquire(key, 0, out retryAfter);

    /// <summary>Takes one permit for a failure. False when none was left; <paramref name="retryAfter"/> is the wait.</summary>
    public bool Fail(string key, out TimeSpan retryAfter) => Acquire(key, 1, out retryAfter);

    public void Dispose() => _limiter.Dispose();

    private bool Acquire(string key, int permits, out TimeSpan retryAfter)
    {
        using var lease = _limiter.AttemptAcquire(key, permits);
        retryAfter = lease.IsAcquired ? TimeSpan.Zero : lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : Window;
        return lease.IsAcquired;
    }
}
