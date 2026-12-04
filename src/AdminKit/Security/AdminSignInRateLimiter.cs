using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>
/// The per-IP limit of sign-in form posts: a fixed window of one minute with
/// <see cref="AdminSignInOptions.RateLimitPerMinute"/> posts per client address (an IPv6 address
/// counts as its /64), no queue. It does not use <c>AddRateLimiter</c>, so the host's rate limiter
/// options do not change. No global limit: the per-account lockout limits attacks on one account.
/// A rejected request gets 429 with <c>Retry-After</c> and does no database work.
/// </summary>
internal sealed class AdminSignInRateLimiter : IDisposable
{
    /// <summary>The form targets that check a credential, relative to the admin path base.</summary>
    public static readonly IReadOnlyList<string> LimitedPaths = ["/login", "/login/mfa", "/login/recovery", "/login/enroll", "/step-up", "/setup", "/invite", "/reset-password"];

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly PartitionedRateLimiter<HttpContext> _limiter;

    public AdminSignInRateLimiter(IOptions<AdminKitOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var permits = options.Value.SignIn.RateLimitPerMinute;
        _limiter = PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = Window, QueueLimit = 0, AutoReplenishment = true }));
    }

    /// <summary>
    /// True for a POST to a sign-in form. The path is compared as routing matches it: without a
    /// trailing slash and in any case (the branch path base is already removed, also for <c>/ADMIN</c>).
    /// </summary>
    public static bool IsLimited(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!HttpMethods.IsPost(request.Method))
        {
            return false;
        }

        var path = request.Path.Value?.TrimEnd('/') ?? string.Empty;
        return LimitedPaths.Any(p => string.Equals(path, p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The partition of an address: IPv4 as is (also when mapped to IPv6), IPv6 as its /64.</summary>
    public static string PartitionKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!IsLimited(context.Request))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        using var lease = _limiter.AttemptAcquire(context);
        if (lease.IsAcquired)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : Window;
        var text = context.RequestServices.GetService<IStringLocalizer<AdminKitStrings>>()?["SignInRateLimited"].Value
            ?? "Too many attempts. Wait a minute and try again.";
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(
            $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>429</title></head><body><p>{WebUtility.HtmlEncode(text)}</p></body></html>",
            context.RequestAborted).ConfigureAwait(false);
    }

    public void Dispose() => _limiter.Dispose();
}
