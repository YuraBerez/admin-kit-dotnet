using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>
/// Keeps the host's implicit default scheme. A host with exactly one scheme and no default uses that
/// scheme as the default. The <c>AdminKit</c> scheme would remove this default, so this sets it
/// explicitly. It changes nothing in every other case.
/// </summary>
internal sealed class AdminKitDefaultScheme : IPostConfigureOptions<AuthenticationOptions>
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

        var hostSchemes = options.Schemes.Where(s => s.Name != AdminKitAuthentication.Scheme).Take(2).ToList();
        if (hostSchemes.Count == 1)
        {
            options.DefaultScheme = hostSchemes[0].Name;
        }
    }
}
