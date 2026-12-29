using AdminKit.Modules;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace AdminKit.Hosting;

/// <summary>
/// An endpoint group inside the admin branch that authenticates with its own bearer scheme, never
/// with the admin cookie (ADR-0024). A friend assembly registers it with
/// <c>services.AddSingleton(new AdminBranchEndpoint(...))</c>. The branch maps <see cref="Map"/>
/// below <see cref="Pattern"/>, adds <see cref="McpEndpointMarker"/> and <see cref="Policy"/> to
/// every endpoint of the group, and maps a marked catch-all below the pattern. Step 5 of the branch
/// selects the bearer path from the marker.
/// </summary>
/// <param name="pattern">The path below the admin prefix: one literal segment <c>/adminkit_&lt;id&gt;</c>.</param>
/// <param name="scheme">The authentication scheme of the endpoints; never <c>AdminKit</c>.</param>
/// <param name="policy">The authorization policy; it names only <paramref name="scheme"/> and requires an authenticated user.</param>
/// <param name="map">Maps the endpoints of the group.</param>
internal sealed class AdminBranchEndpoint(string pattern, string scheme, string policy, Action<IEndpointRouteBuilder> map)
{
    public string Pattern { get; } = pattern;

    public string Scheme { get; } = scheme;

    public string Policy { get; } = policy;

    public Action<IEndpointRouteBuilder> Map { get; } = map;

    /// <summary>The first (and only) segment of <see cref="Pattern"/>, without the slash.</summary>
    public string Segment => Pattern.TrimStart('/');

    /// <summary>The start errors of the registrations: pattern, scheme, default schemes and policy.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<AdminBranchEndpoint> registrations, AuthenticationOptions authentication, AuthorizationOptions authorization)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(authentication);
        ArgumentNullException.ThrowIfNull(authorization);
        var errors = new List<string>();
        if (registrations.Count == 0)
        {
            return errors;
        }

        foreach (var duplicate in registrations.GroupBy(r => r.Pattern, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add($"AdminKit branch endpoint: the pattern '{duplicate.Key}' is registered more than once.");
        }

        foreach (var duplicate in registrations.GroupBy(r => r.Scheme, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"AdminKit branch endpoint: the scheme '{duplicate.Key}' is used by more than one registration.");
        }

        var defaults = new (string Name, string? Value)[]
        {
            (nameof(AuthenticationOptions.DefaultScheme), authentication.DefaultScheme),
            (nameof(AuthenticationOptions.DefaultAuthenticateScheme), authentication.DefaultAuthenticateScheme),
            (nameof(AuthenticationOptions.DefaultChallengeScheme), authentication.DefaultChallengeScheme),
            (nameof(AuthenticationOptions.DefaultForbidScheme), authentication.DefaultForbidScheme),
            (nameof(AuthenticationOptions.DefaultSignInScheme), authentication.DefaultSignInScheme),
            (nameof(AuthenticationOptions.DefaultSignOutScheme), authentication.DefaultSignOutScheme),
        };

        // The host's UseAuthentication would run the cookie handler on the endpoint path before the
        // branch, and it can renew the cookie there.
        foreach (var (name, value) in defaults.Take(2))
        {
            if (string.Equals(value, AdminKitAuthentication.Scheme, StringComparison.Ordinal))
            {
                errors.Add($"AdminKit branch endpoint: AuthenticationOptions.{name} is '{AdminKitAuthentication.Scheme}'. The admin cookie must never be authenticated before the admin branch. Remove this default; AdminKit sets its login as the challenge of a host without a scheme of its own.");
            }
        }

        foreach (var registration in registrations)
        {
            var where = $"AdminKit branch endpoint '{registration.Pattern}'";
            if (!IsValidPattern(registration.Pattern))
            {
                errors.Add($"{where}: the pattern must be one literal segment in the reserved prefix, '/{AdminReservedIds.Prefix}_<id>' (lowercase letters, digits and '_').");
            }

            if (string.Equals(registration.Scheme, AdminKitAuthentication.Scheme, StringComparison.Ordinal))
            {
                errors.Add($"{where}: the scheme cannot be the admin cookie scheme '{AdminKitAuthentication.Scheme}'.");
            }
            else if (!authentication.SchemeMap.ContainsKey(registration.Scheme))
            {
                errors.Add($"{where}: the scheme '{registration.Scheme}' is not registered.");
            }

            // The host's UseAuthentication or a host [Authorize] would run the handler outside the branch.
            foreach (var (name, value) in defaults)
            {
                if (string.Equals(value, registration.Scheme, StringComparison.Ordinal))
                {
                    errors.Add($"{where}: the scheme '{registration.Scheme}' is AuthenticationOptions.{name}. It must run only inside the admin branch; remove it from the defaults.");
                }
            }

            var policy = authorization.GetPolicy(registration.Policy);
            if (policy is null)
            {
                errors.Add($"{where}: the authorization policy '{registration.Policy}' is not registered.");
            }
            else if (policy.AuthenticationSchemes.Count != 1 || !string.Equals(policy.AuthenticationSchemes[0], registration.Scheme, StringComparison.Ordinal)
                || !policy.Requirements.OfType<DenyAnonymousAuthorizationRequirement>().Any())
            {
                errors.Add($"{where}: the authorization policy '{registration.Policy}' must name only the scheme '{registration.Scheme}' and require an authenticated user.");
            }
        }

        return errors;
    }

    private static bool IsValidPattern(string pattern)
    {
        const string start = "/" + AdminReservedIds.Prefix + "_";
        return pattern.Length > start.Length
            && pattern.StartsWith(start, StringComparison.Ordinal)
            && pattern[start.Length..].All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
    }
}

/// <summary>
/// The endpoint metadata of every endpoint below a registered <see cref="AdminBranchEndpoint"/>. Step 5
/// of the branch selects the bearer path when the selected endpoint has it.
/// </summary>
/// <param name="scheme">The authentication scheme of the endpoint.</param>
internal sealed class McpEndpointMarker(string scheme)
{
    public string Scheme { get; } = scheme;
}

/// <summary>The route rule that keeps every path below a registered pattern on a marked endpoint.</summary>
internal static class AdminBranchRoutes
{
    /// <summary>
    /// True when <paramref name="endpoint"/> (an endpoint without the marker) can win a path below
    /// <paramref name="registration"/> against the marked routes: its first segment is a literal
    /// equal to the pattern segment, or its <see cref="RouteEndpoint.Order"/> is below 0 and its
    /// first segment is not a literal that differs from the pattern segment. A route whose first
    /// segment is a parameter, a catch-all or a complex segment, with order 0 or more, loses on
    /// precedence against the literal first segment of the marked routes.
    /// </summary>
    public static bool CanShadow(RouteEndpoint endpoint, AdminBranchEndpoint registration)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(registration);
        if (endpoint.RoutePattern.PathSegments.Count == 0)
        {
            return false;
        }

        var first = endpoint.RoutePattern.PathSegments[0];
        var literal = first is { IsSimple: true, Parts: [RoutePatternLiteralPart part] } ? part.Content : null;
        if (literal is not null && string.Equals(literal, registration.Segment, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return endpoint.Order < 0 && literal is null;
    }

    /// <summary>The start errors for the unmarked routes that can shadow a registration.</summary>
    public static IReadOnlyList<string> Check(IEnumerable<EndpointDataSource> sources, IReadOnlyList<AdminBranchEndpoint> registrations)
    {
        var errors = new List<string>();
        if (registrations.Count == 0)
        {
            return errors;
        }

        foreach (var endpoint in sources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>())
        {
            if (endpoint.Metadata.GetMetadata<McpEndpointMarker>() is not null)
            {
                continue;
            }

            foreach (var registration in registrations.Where(r => CanShadow(endpoint, r)))
            {
                errors.Add($"The admin route '{endpoint.RoutePattern.RawText}' ({endpoint.DisplayName}) can match paths below '{registration.Pattern}', which belong to the AdminKit branch endpoint. Move the route to another path.");
            }
        }

        return errors;
    }
}
