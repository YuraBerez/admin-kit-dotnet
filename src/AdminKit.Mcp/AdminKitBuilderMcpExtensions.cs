using AdminKit.Mcp;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace AdminKit;

/// <summary>Adds the MCP server to AdminKit.</summary>
public static class AdminKitBuilderMcpExtensions
{
    /// <summary>
    /// Adds the MCP server of AdminKit (module ID <c>adminkit_mcp</c>, permissions <c>adminkit_mcp.use</c> and
    /// <c>adminkit_mcp.tokens.manage</c>, both granted to no built-in role). <c>MapAdminKit</c> then also maps
    /// the endpoint <c>{prefix}/adminkit_mcp</c> (stateless Streamable HTTP, <c>POST</c> only) inside the admin
    /// branch, with its own bearer scheme <c>AdminKit.Mcp</c>. A host MCP server in the same process must be
    /// stateless (the default); it never sees the AdminKit tools, and the AdminKit endpoint never runs the
    /// host tools, prompts, resources, handlers or filters.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="configure">Sets the <see cref="AdminMcpOptions"/>: the opt-ins for each entity and the limits.</param>
    /// <returns>The AdminKit builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A limit is out of its range.</exception>
    /// <exception cref="InvalidOperationException">AddMcp was already called.</exception>
    public static AdminKitBuilder AddMcp(this AdminKitBuilder builder, Action<AdminMcpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(d => d.ServiceType == typeof(AdminMcpOptions)))
        {
            throw new InvalidOperationException("AddMcp was already called. Call it once, with all the MCP settings.");
        }

        var options = new AdminMcpOptions();
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);

        // The transport only. No delegate: SessionMode stays the host's value (Stateless by default), and the
        // start check in MapAdminKit refuses any other mode (ADR-0024 amendment).
        services.AddMcpServer().WithHttpTransport();
        services.TryAddSingleton<AdminMcpTools>();
        services.TryAddSingleton<AdminMcpSessionIsolation>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<HttpServerTransportOptions>, AdminMcpTransportSetup>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, AdminMcpOptionsValidator>());

        services.TryAddScoped<IAdminMcpTokenAuthenticator, NoTokenAuthenticator>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AdminMcpBearerHandler>(AdminMcpAuthentication.Scheme, displayName: null, configureOptions: null);
        services.AddAuthorizationBuilder().AddPolicy(AdminMcpAuthentication.Policy, p => p.AddAuthenticationSchemes(AdminMcpAuthentication.Scheme).RequireAuthenticatedUser());
        services.AddSingleton(AdminMcpEndpoint.Registration);

        return builder.AddModule(new McpModule());
    }
}
