using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Audit;

/// <summary>The IP address and the correlation ID of the current request, for a hook that is not in a request scope.</summary>
internal static class AdminAuditRequest
{
    /// <summary>
    /// From the <see cref="IAdminContext"/> of the current request. Without a request (a command, a
    /// job) the IP is null and the correlation ID is the trace ID, or a new ID.
    /// </summary>
    public static (IPAddress? Ip, string CorrelationId) Of(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext?.RequestServices.GetService<IAdminContext>();
        return (context?.RemoteIp, context?.CorrelationId ?? CorrelationId());
    }

    /// <summary>The trace ID of the current activity, or a new ID.</summary>
    public static string CorrelationId() => Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}
