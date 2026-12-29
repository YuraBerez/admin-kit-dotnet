using AdminKit.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>
/// Keeps the host's implicit default scheme. A host with exactly one scheme and no default uses that
/// scheme as the default. The AdminKit schemes (the <c>AdminKit</c> cookie and the scheme of each
/// <see cref="AdminBranchEndpoint"/>) would remove this default, so this sets it explicitly. A host
/// with no scheme of its own and a branch endpoint keeps the AdminKit login as its challenge, but no
/// default authenticate scheme, so the admin cookie is never authenticated before the branch. It
/// changes nothing in every other case.
/// </summary>
internal sealed class AdminKitDefaultScheme(IEnumerable<AdminBranchEndpoint> registrations) : IPostConfigureOptions<AuthenticationOptions>
{
    public const string SuppressAutoDefaultSchemeSwitch = "Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme";

    public void PostConfigure(string? name, AuthenticationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // With the switch, the host had no implicit default before AdminKit either.
        if (AppContext.TryGetSwitch(SuppressAutoDefaultSchemeSwitch, out var suppressed) && suppressed)
        {
            return;
        }

        if (options.DefaultScheme is not null || options.DefaultAuthenticateScheme is not null || options.DefaultChallengeScheme is not null)
        {
            return;
        }

        var own = registrations.Select(r => r.Scheme).Append(AdminKitAuthentication.Scheme).ToHashSet(StringComparer.Ordinal);
        var hostSchemes = options.Schemes.Where(s => !own.Contains(s.Name)).Take(2).ToList();
        if (hostSchemes.Count == 1)
        {
            options.DefaultScheme = hostSchemes[0].Name;
        }
        else if (hostSchemes.Count == 0 && own.Count > 1)
        {
            // Forbid falls back to the challenge scheme; authenticate has no default (two schemes).
            options.DefaultChallengeScheme = AdminKitAuthentication.Scheme;
        }
    }
}
