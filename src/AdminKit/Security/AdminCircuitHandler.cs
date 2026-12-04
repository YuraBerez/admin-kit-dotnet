using AdminKit.Hosting;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Security;

/// <summary>
/// Fills the circuit's <see cref="AdminContext"/> from the hub request when an admin circuit opens.
/// The hub endpoint requires the <c>AdminKit</c> policy, so its user is the admin. Host circuits
/// are not changed.
/// </summary>
internal sealed class AdminCircuitHandler(IHttpContextAccessor accessor, AdminContext context) : CircuitHandler
{
    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } http && AdminKitBranch.IsAdminRequest(http))
        {
            context.Capture(http);
        }

        return Task.CompletedTask;
    }
}
