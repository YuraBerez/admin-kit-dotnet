using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Modules;

/// <summary>
/// Start check V19: a module (or the host) must not replace the services that make every admin
/// check, or change the <c>AdminKit</c> policy. It resolves the services, so it runs in the start
/// service, not when the catalog is built.
/// </summary>
internal static class AdminSecurityServicesCheck
{
    public static async Task<IReadOnlyList<string>> CheckAsync(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var errors = new List<string>();
        using (var scope = services.CreateScope())
        {
            Check<IAdminAuthorization, AdminAuthorization>(scope.ServiceProvider, errors);
            Check<IAdminAuditLog, AdminAuditLog>(scope.ServiceProvider, errors);
            Check<IAdminContext, AdminContext>(scope.ServiceProvider, errors);
        }

        var policy = await services.GetRequiredService<IAuthorizationPolicyProvider>()
            .GetPolicyAsync(AdminKitAuthentication.Policy).ConfigureAwait(false);
        var unchanged = policy is not null
            && policy.AuthenticationSchemes.SequenceEqual([AdminKitAuthentication.Scheme])
            && policy.Requirements.Count == 1
            && policy.Requirements[0] is DenyAnonymousAuthorizationRequirement;
        if (!unchanged)
        {
            errors.Add($"The authorization policy '{AdminKitAuthentication.Policy}' was changed. AdminKit owns this policy; a module or the host must not replace it.");
        }

        return errors;
    }

    private static void Check<TService, TExpected>(IServiceProvider services, List<string> errors)
        where TService : notnull
    {
        var found = services.GetRequiredService<TService>().GetType();
        if (found != typeof(TExpected))
        {
            errors.Add($"The service {typeof(TService).FullName} was replaced by {found.FullName}. AdminKit's security services cannot be replaced by a module or the host.");
        }
    }
}
