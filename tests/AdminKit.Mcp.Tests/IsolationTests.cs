using System.Reflection;
using AdminKit.Hosting;
using AdminKit.Mcp.Tests.Pipeline;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests;

/// <summary>The wrapper of ConfigureSessionOptions, the reset, the start checks and the SDK pins (ADR-0024, "Isolation from a host MCP server").</summary>
public sealed class IsolationTests
{
    private static readonly AdminMcpToolRegistration AdminRegistration = TestTools.Probe(() => "admin");

    private static readonly McpServerTool AdminTool = AdminRegistration.Tool;

    /// <summary>
    /// Every public instance member of <see cref="McpServerOptions"/> and what the isolation does with it. A new
    /// SDK member fails this test (also on the newest 2.x leg of CI), so the reset list gets a review first.
    /// </summary>
    private static readonly Dictionary<string, string> ServerOptionsMembers = new(StringComparer.Ordinal)
    {
        ["ServerInfo"] = "reset: AdminKit name and version",
        ["Capabilities"] = "reset: null",
        ["ProtocolVersion"] = "reset: null (the handler reads the host value first, see docs/mcp.md)",
        ["InitializationTimeout"] = "ignored: the initialize handshake timeout; no host code runs for it",
        ["ServerInstructions"] = "reset: AdminKit text",
        ["ScopeRequests"] = "checked: must be false (stateless)",
        ["KnownClientInfo"] = "reset: null",
        ["KnownClientCapabilities"] = "reset: null",
        ["Handlers"] = "reset: new",
        ["Filters"] = "reset: new, only the AdminKit filters (guard, call filter, list-tools filter)",
        ["ToolCollection"] = "reset: the AdminKit tools",
        ["ResourceCollection"] = "reset: null",
        ["PromptCollection"] = "reset: null",
        ["MaxSamplingOutputTokens"] = "ignored: obsolete; sampling needs a server-to-client request, which the stateless transport does not support",
        ["RequestHandlers"] = "reset: null, by reflection (MCPEXP002)",
    };

    /// <summary>Every public instance member of <see cref="HttpServerTransportOptions"/> and its disposition.</summary>
    private static readonly Dictionary<string, string> TransportMembers = new(StringComparer.Ordinal)
    {
        ["ConfigureSessionOptions"] = "wrapped; checked at start and on each request: the AdminKit wrapper",
        ["RunSessionHandler"] = "warned: a start warning (MCPEXP002); it also runs for the admin endpoint",
        ["SessionMode"] = "checked at start and on each request: Stateless",
        ["Stateless"] = "checked: a proxy of SessionMode",
        ["EnableLegacySse"] = "ignored: obsolete; MapMcp throws for it in stateless mode",
        ["EventStreamStore"] = "ignored: obsolete; stateful sessions only",
        ["SessionMigrationHandler"] = "ignored: obsolete; stateful sessions only",
        ["PerSessionExecutionContext"] = "ignored: obsolete; stateful sessions only",
        ["IdleTimeout"] = "ignored: obsolete; stateful sessions only",
        ["MaxIdleSessionCount"] = "ignored: obsolete; stateful sessions only",
        ["TimeProvider"] = "ignored: the idle tracking of stateful sessions only",
    };

    [Fact]
    public void Pin_every_public_member_of_McpServerOptions()
    {
        Assert.Equal(ServerOptionsMembers.Keys.Order(StringComparer.Ordinal), PublicMembers(typeof(McpServerOptions)));
        Assert.Equal(ServerOptionsMembers.Keys.Order(StringComparer.Ordinal), AdminMcpSdkMembers.ServerOptions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Pin_every_public_member_of_HttpServerTransportOptions()
    {
        Assert.Equal(TransportMembers.Keys.Order(StringComparer.Ordinal), PublicMembers(typeof(HttpServerTransportOptions)));
        Assert.Equal(TransportMembers.Keys.Order(StringComparer.Ordinal), AdminMcpSdkMembers.TransportOptions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_running_SDK_has_no_unknown_member()
    {
        Assert.Equal((0, 0), Count(AdminMcpSdkMembers.Unknown(typeof(McpServerOptions), AdminMcpSdkMembers.ServerOptions)));
        Assert.Equal((0, 0), Count(AdminMcpSdkMembers.Unknown(typeof(HttpServerTransportOptions), AdminMcpSdkMembers.TransportOptions)));
    }

    [Fact]
    public void An_unknown_member_that_can_carry_host_code_stops_the_start_with_the_member_and_the_SDK_version()
    {
        var logs = new ListLogger();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var isolation = TestTools.Isolation(Tools(), factory.CreateLogger<AdminMcpSessionIsolation>());

        var error = Assert.Throws<InvalidOperationException>(() => isolation.CheckSdkMembers(typeof(NewHookOptions), Known));

        Assert.Contains("NewHookOptions.OnRequest", error.Message, StringComparison.Ordinal);
        Assert.Contains("AdminKit.Mcp doesn't know this SDK option", error.Message, StringComparison.Ordinal);
        Assert.Contains("Upgrade AdminKit.Mcp", error.Message, StringComparison.Ordinal);
        Assert.Contains(AdminMcpSdkMembers.SdkVersion(typeof(NewHookOptions)), error.Message, StringComparison.Ordinal);
        Assert.Empty(logs.Entries);
    }

    [Fact]
    public void An_unknown_plain_value_member_gives_one_warning_only()
    {
        var logs = new ListLogger();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var isolation = TestTools.Isolation(Tools(), factory.CreateLogger<AdminMcpSessionIsolation>());

        isolation.CheckSdkMembers(typeof(NewValueOptions), Known);

        var entry = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("NewValueOptions.MaxThings", entry.Message, StringComparison.Ordinal);
        Assert.Contains("Upgrade AdminKit.Mcp", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_kind_of_unknown_member_is_classified()
    {
        var (code, plain) = AdminMcpSdkMembers.Unknown(typeof(EveryKind), Known);

        Assert.Equal(["Container", "Event", "Field", "Handler", "Handlers", "Hooks", "Primitive", "Service", "Tools"], code.Order(StringComparer.Ordinal));
        Assert.Equal(["Count", "Limits", "Mode", "Name", "Names", "Record", "Timeout", "Version"], plain.Order(StringComparer.Ordinal));
    }

    private static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal) { "Existing" };

    private static (int, int) Count((IReadOnlyList<string> Code, IReadOnlyList<string> Plain) unknown) => (unknown.Code.Count, unknown.Plain.Count);

    [Fact]
    public async Task A_request_on_another_endpoint_calls_the_host_delegate_once_and_changes_nothing()
    {
        var calls = 0;
        var (isolation, transport) = Setup((_, _, _) =>
        {
            calls++;
            return Task.CompletedTask;
        });
        var options = HostOptions();
        var tools = options.ToolCollection;

        await transport.ConfigureSessionOptions!(Context(), options, CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Same(tools, options.ToolCollection);
        Assert.Equal("Host instructions", options.ServerInstructions);
        Assert.NotNull(RequestHandlers.GetValue(options));
        Assert.NotNull(isolation);
    }

    [Fact]
    public async Task A_request_on_another_endpoint_without_a_host_delegate_does_nothing()
    {
        var (_, transport) = Setup(null);
        var options = HostOptions();

        await transport.ConfigureSessionOptions!(Context(), options, CancellationToken.None);

        Assert.Equal("Host instructions", options.ServerInstructions);
    }

    [Fact]
    public async Task An_admin_request_does_not_call_the_host_delegate_and_resets_every_value()
    {
        var calls = 0;
        var (_, transport) = Setup((_, _, _) =>
        {
            calls++;
            return Task.CompletedTask;
        });
        var options = HostOptions();
        var hostHandlers = options.Handlers;
        var hostFilters = options.Filters;

        await transport.ConfigureSessionOptions!(Context(admin: true), options, CancellationToken.None);

        Assert.Equal(0, calls);
        Assert.Equal(["adminkit_probe"], options.ToolCollection!.PrimitiveNames);
        Assert.Same(AdminTool, options.ToolCollection["adminkit_probe"]);
        Assert.Null(options.PromptCollection);
        Assert.Null(options.ResourceCollection);
        Assert.NotSame(hostHandlers, options.Handlers);
        Assert.Null(options.Handlers.ListToolsHandler);
        Assert.Null(options.Handlers.CallToolHandler);
        Assert.NotSame(hostFilters, options.Filters);
        Assert.Equal(2, options.Filters.Request.CallToolFilters.Count);
        Assert.Single(options.Filters.Request.ListToolsFilters);
        Assert.Empty(options.Filters.Message.IncomingFilters);
        Assert.Empty(options.Filters.Message.OutgoingFilters);
        Assert.Null(RequestHandlers.GetValue(options));
        Assert.Equal("AdminKit", options.ServerInfo!.Name);
        Assert.Equal(AdminMcpSessionIsolation.Instructions, options.ServerInstructions);
        Assert.Null(options.ProtocolVersion);
        Assert.Null(options.KnownClientInfo);
        Assert.Null(options.KnownClientCapabilities);
        Assert.Null(options.Capabilities);
    }

    [Fact]
    public async Task An_admin_request_with_ScopeRequests_true_throws()
    {
        var (_, transport) = Setup(null);
        var options = HostOptions();
        options.ScopeRequests = true;

        var error = Assert.Throws<InvalidOperationException>(() => transport.ConfigureSessionOptions!(Context(admin: true), options, CancellationToken.None).GetAwaiter().GetResult());
        Assert.Contains("ScopeRequests", error.Message, StringComparison.Ordinal);
        Assert.Equal("Host instructions", options.ServerInstructions);
    }

    [Fact]
    public void An_admin_request_before_MapAdminKit_throws()
    {
        var isolation = Isolation();
        var options = HostOptions();

        var error = Assert.Throws<InvalidOperationException>(() => isolation.Isolate(options));
        Assert.Contains("not mapped", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false, "AdminKit.Mcp")]
    [InlineData(false, true, null)]
    [InlineData(true, true, "Another.Scheme")]
    [InlineData(true, false, "Another.Scheme")]
    public void An_endpoint_with_one_marker_or_a_foreign_scheme_fails_closed(bool marker, bool metadata, string? scheme)
    {
        var context = new DefaultHttpContext();
        var items = new List<object>();
        if (marker)
        {
            items.Add(new McpEndpointMarker(scheme!));
        }

        if (metadata)
        {
            items.Add(AdminMcpEndpointMetadata.Instance);
        }

        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(items), "test"));

        var error = Assert.Throws<InvalidOperationException>(() => AdminMcpSessionIsolation.IsAdminRequest(context));
        Assert.Contains("only one of the two AdminKit markers", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_endpoint_or_markers_the_request_is_not_an_admin_request()
    {
        Assert.False(AdminMcpSessionIsolation.IsAdminRequest(new DefaultHttpContext()));
        Assert.False(AdminMcpSessionIsolation.IsAdminRequest(Context()));
        Assert.True(AdminMcpSessionIsolation.IsAdminRequest(Context(admin: true)));
    }

    [Fact]
    public void The_post_configure_wraps_once_and_keeps_the_host_delegate()
    {
        Func<HttpContext, McpServerOptions, CancellationToken, Task> host = (_, _, _) => Task.CompletedTask;
        var setup = new AdminMcpTransportSetup(Isolation());
        var transport = new HttpServerTransportOptions { ConfigureSessionOptions = host };

        setup.PostConfigure(null, transport);
        var first = transport.ConfigureSessionOptions;
        setup.PostConfigure(null, transport);

        Assert.Same(first, transport.ConfigureSessionOptions);
        Assert.True(AdminMcpSessionIsolation.IsWrapper(first));
        Assert.Same(host, ((AdminMcpSessionWrapper)first!.Target!).Host);
    }

    [Theory]
    [InlineData(HttpServerSessionMode.Stateful)]
    [InlineData(HttpServerSessionMode.StatefulForInitializeClients)]
    public void The_start_fails_when_the_transport_is_not_stateless(HttpServerSessionMode mode)
    {
        var (isolation, transport) = Setup(null, check: false);
        transport.SessionMode = mode;

        var error = Assert.Throws<InvalidOperationException>(() => isolation.CheckTransport(transport));
        Assert.Contains($"SessionMode is {mode}", error.Message, StringComparison.Ordinal);
        Assert.Contains("host MCP server", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_fails_when_a_later_host_post_configure_replaces_the_wrapper()
    {
        var (isolation, transport) = Setup(null, check: false);
        transport.ConfigureSessionOptions = (_, _, _) => Task.CompletedTask;

        var error = Assert.Throws<InvalidOperationException>(() => isolation.CheckTransport(transport));
        Assert.Contains("is not the AdminKit wrapper", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_start_fails_when_a_later_host_post_configure_wraps_the_wrapper()
    {
        var (isolation, transport) = Setup(null, check: false);
        var inner = transport.ConfigureSessionOptions!;
        transport.ConfigureSessionOptions = (c, o, t) => inner(c, o, t);

        var error = Assert.Throws<InvalidOperationException>(() => isolation.CheckTransport(transport));
        Assert.Contains("is not the AdminKit wrapper", error.Message, StringComparison.Ordinal);
        Assert.False(AdminMcpSessionIsolation.IsWrapper(null));
    }

    [Fact]
    public void A_host_RunSessionHandler_gives_a_start_warning_only()
    {
        var logs = new ListLogger();
        using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
        var isolation = TestTools.Isolation(Tools(), factory.CreateLogger<AdminMcpSessionIsolation>());
        var transport = new HttpServerTransportOptions();
        new AdminMcpTransportSetup(isolation).PostConfigure(null, transport);

        isolation.CheckTransport(transport);
        Assert.Empty(logs.Entries);

        // Set by reflection: the property is experimental (MCPEXP002), and the tests suppress no rule either.
        Func<HttpContext, McpServer, CancellationToken, Task> run = (_, _, _) => Task.CompletedTask;
        typeof(HttpServerTransportOptions).GetProperty(AdminMcpSessionIsolation.RunSessionHandlerName)!.SetValue(transport, run);
        isolation.CheckTransport(transport);

        var entry = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("RunSessionHandler", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_RequestHandlers_property_of_the_SDK_has_the_expected_shape()
    {
        var property = AdminMcpSessionIsolation.RequestHandlersProperty(typeof(McpServerOptions));

        Assert.Equal(AdminMcpSessionIsolation.RequestHandlersName, property.Name);
    }

    [Theory]
    [InlineData(typeof(NoProperty), "does not exist")]
    [InlineData(typeof(PrivateSetter), "has no public setter")]
    [InlineData(typeof(GetOnly), "has no public setter")]
    [InlineData(typeof(OtherElement), "not IList<ModelContextProtocol.Server.McpServerRequestHandler>")]
    [InlineData(typeof(OtherCollection), "not IList<ModelContextProtocol.Server.McpServerRequestHandler>")]
    [InlineData(typeof(NotGeneric), "not IList<ModelContextProtocol.Server.McpServerRequestHandler>")]
    public void The_start_fails_closed_when_RequestHandlers_changed(Type optionsType, string expected)
    {
        var error = Assert.Throws<InvalidOperationException>(() => AdminMcpSessionIsolation.RequestHandlersProperty(optionsType));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_call_tool_guard_allows_only_the_AdminKit_instance_with_its_own_name()
    {
        var tools = Tools();
        var foreign = McpServerTool.Create(() => "host", new McpServerToolCreateOptions { Name = "adminkit_probe" });

        Assert.True(tools.IsOwn(AdminTool, "adminkit_probe"));
        Assert.False(tools.IsOwn(foreign, "adminkit_probe"));
        Assert.False(tools.IsOwn(AdminTool, "other"));
        Assert.False(tools.IsOwn(null, "adminkit_probe"));
        Assert.False(tools.IsOwn(AdminTool, null));
    }

    [Fact]
    public void A_tool_name_registered_twice_throws()
    {
        var copy = TestTools.Probe(() => "copy");

        var error = Assert.Throws<InvalidOperationException>(() => new AdminMcpTools([AdminRegistration, copy]));
        Assert.Contains("more than once", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_endpoint_guard_refuses_a_request_after_the_transport_changed()
    {
        var (_, transport) = Setup(null);
        var calls = 0;
        var endpoint = new RouteEndpointBuilder(_ =>
        {
            calls++;
            return Task.CompletedTask;
        }, RoutePatternFactory.Parse("/"), 0);
        AdminMcpSessionIsolation.Guard(endpoint, transport, NullLogger.Instance);

        var ok = new DefaultHttpContext();
        await endpoint.RequestDelegate!(ok);
        transport.ConfigureSessionOptions = (_, _, _) => Task.CompletedTask;
        var replaced = new DefaultHttpContext();
        await endpoint.RequestDelegate(replaced);
        transport.ConfigureSessionOptions = null;
        new AdminMcpTransportSetup(Isolation()).PostConfigure(null, transport);
        transport.SessionMode = HttpServerSessionMode.Stateful;
        var stateful = new DefaultHttpContext();
        await endpoint.RequestDelegate(stateful);

        Assert.Equal(1, calls);
        Assert.Equal(StatusCodes.Status200OK, ok.Response.StatusCode);
        Assert.Equal(StatusCodes.Status500InternalServerError, replaced.Response.StatusCode);
        Assert.Equal(StatusCodes.Status500InternalServerError, stateful.Response.StatusCode);
    }

    [Fact]
    public void The_endpoint_guard_skips_an_endpoint_without_a_request_delegate()
    {
        var endpoint = new RouteEndpointBuilder(null, RoutePatternFactory.Parse("/"), 0);

        AdminMcpSessionIsolation.Guard(endpoint, new HttpServerTransportOptions(), NullLogger.Instance);

        Assert.Null(endpoint.RequestDelegate);
    }

    private static PropertyInfo RequestHandlers => AdminMcpSessionIsolation.RequestHandlersProperty(typeof(McpServerOptions));

    private static string[] PublicMembers(Type type) =>
    [
        .. type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m is not ConstructorInfo && m is not MethodInfo { IsSpecialName: true })
            .Select(m => m.Name)
            .Order(StringComparer.Ordinal),
    ];

    private static AdminMcpTools Tools() => new([AdminRegistration]);

    private static AdminMcpSessionIsolation Isolation() => TestTools.Isolation(Tools(), NullLogger<AdminMcpSessionIsolation>.Instance);

    private static (AdminMcpSessionIsolation Isolation, HttpServerTransportOptions Transport) Setup(Func<HttpContext, McpServerOptions, CancellationToken, Task>? host, bool check = true)
    {
        var isolation = Isolation();
        var transport = new HttpServerTransportOptions { ConfigureSessionOptions = host };
        new AdminMcpTransportSetup(isolation).PostConfigure(null, transport);
        if (check)
        {
            isolation.CheckTransport(transport);
        }

        return (isolation, transport);
    }

    private static DefaultHttpContext Context(bool admin = false)
    {
        var context = new DefaultHttpContext();
        var metadata = admin
            ? new EndpointMetadataCollection(new McpEndpointMarker(AdminMcpAuthentication.Scheme), AdminMcpEndpointMetadata.Instance)
            : new EndpointMetadataCollection(new object());
        context.SetEndpoint(new Endpoint(null, metadata, admin ? "admin" : "host"));
        return context;
    }

    /// <summary>Server options as a host leaves them: its own tool, prompt, resource, handler, filters and request handlers.</summary>
    private static McpServerOptions HostOptions()
    {
        var options = new McpServerOptions
        {
            ScopeRequests = false,
            ServerInstructions = "Host instructions",
            ServerInfo = new Implementation { Name = "Host", Version = "1.0" },
            ProtocolVersion = "2025-11-25",
            KnownClientInfo = new Implementation { Name = "Client", Version = "1.0" },
            KnownClientCapabilities = new ClientCapabilities(),
            Capabilities = new ServerCapabilities(),
            ToolCollection = [McpServerTool.Create(() => "host", new McpServerToolCreateOptions { Name = "host_tool" })],
            PromptCollection = [McpServerPrompt.Create(() => "prompt", new McpServerPromptCreateOptions { Name = "host_prompt" })],
            ResourceCollection = [McpServerResource.Create(() => "resource", new McpServerResourceCreateOptions { Name = "host_resource", UriTemplate = "test://host" })],
        };
        options.Handlers.ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult());
        options.Filters.Request.ListToolsFilters.Add(next => next);
        options.Filters.Message.IncomingFilters.Add(next => next);
        var element = RequestHandlers.PropertyType.GetGenericArguments()[0];
        RequestHandlers.SetValue(options, Activator.CreateInstance(typeof(List<>).MakeGenericType(element)));
        return options;
    }

    private sealed class NewHookOptions
    {
        public Func<HttpContext, Task>? Existing { get; set; }

        public Func<HttpContext, Task>? OnRequest { get; set; }
    }

    private sealed class NewValueOptions
    {
        public Func<HttpContext, Task>? Existing { get; set; }

        public int MaxThings { get; set; }
    }

    private sealed class EveryKind
    {
        public event EventHandler? Event
        {
            add => Field += () => value?.Invoke(this, EventArgs.Empty);
            remove { }
        }

        public Action? Field = () => { };

        public Func<Task>? Handler { get; set; }

        public McpServerHandlers? Handlers { get; set; }

        public IList<Func<Task>>? Hooks { get; set; }

        public IMcpServerPrimitive? Primitive { get; set; }

        public IServiceProvider? Service { get; set; }

        public McpServerPrimitiveCollection<McpServerTool>? Tools { get; set; }

        public Holder? Container { get; set; }

        public int Count { get; set; }

        public HttpServerSessionMode Mode { get; set; }

        public string? Name { get; set; }

        public IReadOnlyList<string>? Names { get; set; }

        public TimeSpan? Timeout { get; set; }

        public Version? Version { get; set; }

        public Release? Record { get; set; }

        public Bounds Limits { get; set; }
    }

    private sealed class Holder
    {
        public Func<Task>? Run { get; set; }
    }

    private readonly record struct Bounds(int Min, int Max);

    private sealed record Release(string Name, Version Number);

    private sealed class NoProperty;

    private sealed class PrivateSetter
    {
        public IList<FakeHandler>? RequestHandlers { get; private set; }
    }

    private sealed class GetOnly
    {
        public IList<FakeHandler>? RequestHandlers { get; }
    }

    private sealed class OtherElement
    {
        public IList<FakeHandler>? RequestHandlers { get; set; }
    }

    private sealed class OtherCollection
    {
        public IEnumerable<FakeHandler>? RequestHandlers { get; set; }
    }

    private sealed class NotGeneric
    {
        public object? RequestHandlers { get; set; }
    }

    private sealed class FakeHandler;
}
