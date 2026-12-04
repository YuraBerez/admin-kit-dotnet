using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace AdminKit.Security;

/// <summary>
/// The admin principal of the scope (request or circuit). The admin never reads the host's
/// <see cref="AuthenticationStateProvider"/>: a host provider (for example the Identity revalidating
/// one) would check admins against the host's user store.
/// </summary>
internal sealed class AdminAuthenticationState
{
    public ClaimsPrincipal User { get; private set; } = new(new ClaimsIdentity());

    public void Set(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        User = user;
    }

    public Task<AuthenticationState> GetAsync() => Task.FromResult(new AuthenticationState(User));
}
