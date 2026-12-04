using System.Net;

namespace AdminKit;

/// <summary>
/// The actor for authorization and audit in the current scope: a request, a Blazor circuit, a job
/// or a command-line command.
/// </summary>
public interface IAdminContext
{
    /// <summary>The current actor.</summary>
    AdminActor Actor { get; }

    /// <summary>True when the admin session passed a multi-factor step.</summary>
    bool IsMfaSession { get; }

    /// <summary>The remote IP address of the request or of the circuit start; null for a job.</summary>
    IPAddress? RemoteIp { get; }

    /// <summary>The correlation ID of the current action.</summary>
    string CorrelationId { get; }
}
