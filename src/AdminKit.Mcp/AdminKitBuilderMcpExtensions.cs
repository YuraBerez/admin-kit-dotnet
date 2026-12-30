using AdminKit.Accounts;
using AdminKit.Mcp;
using AdminKit.Mcp.Pages;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using AdminKit.Mcp.Tools;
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

        // The request pipeline (ADR-0024, amendment "request pipeline").
        services.TryAddSingleton<AdminMcpCallFilter>();
        services.TryAddSingleton<AdminMcpListToolsFilter>();
        services.TryAddSingleton<McpCallLimits>();
        services.TryAddSingleton<McpRowBudget>();
        services.TryAddSingleton<McpAuditBuffer>();
        services.TryAddSingleton<McpAuditHealth>();
        services.TryAddScoped<AdminMcpCallState>();
        services.TryAddScoped<AdminMcpTokenRecheck>();
        services.TryAddScoped<AdminMcpRows>();
        services.TryAddScoped<AdminMcpAuditReads>();
        services.TryAddScoped<AdminMcpWrites>();
        services.TryAddScoped<IAdminMcpCall, AdminMcpCall>();
        services.TryAddSingleton<McpEntityExposure>();

        // The entity read tools (ADR-0024, amendment "entity read tools").
        services.TryAddScoped<EntityAccess>();
        services.AddSingleton(EntityReadTools.Whoami());
        services.AddSingleton(EntityReadTools.ListEntities());
        services.AddSingleton(EntityReadTools.DescribeEntity());
        services.AddSingleton(EntityReadTools.SearchRows());
        services.AddSingleton(EntityReadTools.GetRow());

        // The entity write tools (ADR-0024, amendment "entity write tools"): listed only for the opt-ins and permissions.
        services.AddSingleton(EntityWriteTools.CreateRow());
        services.AddSingleton(EntityWriteTools.UpdateRow());
        services.AddSingleton(EntityWriteTools.RunRowAction());
        services.TryAddSingleton<IMcpAuditSink, McpAuditSink>();
        services.AddSingleton<McpAuditFlusher>();
        services.AddHostedService(sp => sp.GetRequiredService<McpAuditFlusher>());
        services.TryAddSingleton<AdminMcpSessionIsolation>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<HttpServerTransportOptions>, AdminMcpTransportSetup>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, AdminMcpOptionsValidator>());

        // The audit-log tools (ADR-0024, amendment "audit tools").
        services.AddSingleton(AuditTools.Search());
        services.AddSingleton(AuditTools.Get());

        // Tokens (ADR-0024, "Token and authentication").
        services.TryAddSingleton<McpTokenCache>();
        services.TryAddSingleton<McpAuthFailureLimiter>();
        services.TryAddSingleton<McpRejectedAudit>();
        services.TryAddScoped<IAdminMcpTokenAuthenticator, McpTokenAuthenticator>();
        services.TryAddScoped<IMcpTokenService, McpTokenService>();
        services.TryAddScoped<IMcpTokenCheck, McpTokenCheck>();
        services.TryAddScoped<McpTokenRequestState>();
        services.AddSingleton<McpTokenCleanupService>();

        // The token UI: a section of /profile/sessions and /admins/{id}/sessions (the sessions section seam of the core).
        services.AddSingleton(new AdminSessionsSection(typeof(McpTokensSection), Order: 100));
        services.AddHostedService(sp => sp.GetRequiredService<McpTokenCleanupService>());

        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AdminMcpBearerHandler>(AdminMcpAuthentication.Scheme, displayName: null, configureOptions: null);

        // adminkit_mcp.use on every call, as a requirement of this policy: an [AdminPermission] attribute
        // would add the cookie scheme. A failure is the forbid of the bearer handler (403, no redirect).
        services.AddAuthorizationBuilder().AddPolicy(AdminMcpAuthentication.Policy, p => p
            .AddAuthenticationSchemes(AdminMcpAuthentication.Scheme)
            .RequireAuthenticatedUser()
            .AddRequirements([.. new AdminPermissionAttribute(McpPermissions.Use).GetRequirements()]));
        services.AddSingleton(AdminMcpEndpoint.Registration);

        return builder.AddModule(new McpModule());
    }
}
