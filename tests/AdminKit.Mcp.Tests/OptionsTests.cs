using AdminKit.Authorization;
using AdminKit.Hosting;
using AdminKit.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests;

public sealed class OptionsTests
{
    [Fact]
    public void The_defaults_are_the_ADR_values()
    {
        var options = new AdminMcpOptions();

        Assert.Equal(TimeSpan.FromDays(30), options.MaxTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(7), options.TokenIdleTimeout);
        Assert.Equal(1_000, options.RowBudgetPerHour);
        Assert.Equal(120, options.RateLimits.CallsPerMinute);
        Assert.Equal(20, options.RateLimits.WriteCallsPerMinute);
        Assert.Equal(10, options.RateLimits.FailedAuthenticationsPerMinute);
        Assert.False(options.FeatureFlags.AllowWrites);
        Assert.Empty(options.Entities);
        Assert.Empty(options.Excluded);
        options.Validate();
    }

    [Theory]
    [InlineData(1, 1, 50)]
    [InlineData(30, 7, 10_000)]
    public void The_bounds_are_allowed(int lifetimeDays, int idleDays, int budget) =>
        new AdminMcpOptions { MaxTokenLifetime = TimeSpan.FromDays(lifetimeDays), TokenIdleTimeout = TimeSpan.FromDays(idleDays), RowBudgetPerHour = budget }.Validate();

    public static TheoryData<string, Action<AdminMcpOptions>> OutOfRange => new()
    {
        { "MaxTokenLifetime", o => o.MaxTokenLifetime = TimeSpan.FromDays(1) - TimeSpan.FromTicks(1) },
        { "MaxTokenLifetime", o => o.MaxTokenLifetime = TimeSpan.FromDays(30) + TimeSpan.FromTicks(1) },
        { "TokenIdleTimeout", o => o.TokenIdleTimeout = TimeSpan.FromHours(23) },
        { "TokenIdleTimeout", o => o.TokenIdleTimeout = TimeSpan.FromDays(8) },
        { "RowBudgetPerHour", o => o.RowBudgetPerHour = 49 },
        { "RowBudgetPerHour", o => o.RowBudgetPerHour = 10_001 },
        { "CallsPerMinute", o => o.RateLimits.CallsPerMinute = 0 },
        { "WriteCallsPerMinute", o => o.RateLimits.WriteCallsPerMinute = 0 },
        { "WriteCallsPerMinute", o => o.RateLimits.WriteCallsPerMinute = 121 },
        { "FailedAuthenticationsPerMinute", o => o.RateLimits.FailedAuthenticationsPerMinute = 0 },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_its_range_fails_in_AddMcp(string name, Action<AdminMcpOptions> configure)
    {
        var services = new ServiceCollection();
        var kit = services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db"));

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => kit.AddMcp(configure));

        Assert.Equal(name, error.ParamName);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(AdminMcpOptions));
    }

    [Fact]
    public void Write_calls_may_equal_the_calls()
    {
        var options = new AdminMcpOptions();
        options.RateLimits.CallsPerMinute = 5;
        options.RateLimits.WriteCallsPerMinute = 5;

        options.Validate();
    }

    [Fact]
    public void Entity_opt_ins_accumulate_for_one_key()
    {
        var options = new AdminMcpOptions()
            .Entity("products", e => e.AllowCreate().AllowActions("a", "b"))
            .Entity("products", e => e.AllowUpdate().RevealSensitive().AllowActions("b", "c"))
            .ExcludeEntity("payments");

        var products = Assert.Single(options.Entities).Value;
        Assert.True(products.CanCreate && products.CanUpdate && products.CanReveal);
        Assert.Equal(["a", "b", "c"], products.Actions.Order(StringComparer.Ordinal));
        Assert.Equal(["payments"], options.Excluded);
    }

    [Fact]
    public void Null_and_blank_arguments_are_refused()
    {
        var options = new AdminMcpOptions();

        Assert.Throws<ArgumentNullException>(() => options.Entity(null!, _ => { }));
        Assert.Throws<ArgumentException>(() => options.Entity(" ", _ => { }));
        Assert.Throws<ArgumentNullException>(() => options.Entity("products", null!));
        Assert.Throws<ArgumentException>(() => options.ExcludeEntity(""));
        Assert.Throws<ArgumentNullException>(() => options.Entity("products", e => e.AllowActions(null!)));
        Assert.Throws<ArgumentException>(() => options.Entity("products", e => e.AllowActions("ok", " ")));
        Assert.Throws<ArgumentNullException>(() => AdminKitBuilderMcpExtensions.AddMcp(null!));
    }

    [Fact]
    public void AddMcp_twice_throws()
    {
        var kit = new ServiceCollection().AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddMcp();

        var error = Assert.Throws<InvalidOperationException>(() => kit.AddMcp());
        Assert.Contains("already called", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddMcp_registers_no_SDK_primitive_one_branch_endpoint_and_the_transport_without_a_session_mode()
    {
        var services = new ServiceCollection();
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddMcp();

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(McpServerTool) || d.ServiceType == typeof(McpServerPrompt) || d.ServiceType == typeof(McpServerResource));
        var registration = (AdminBranchEndpoint)Assert.Single(services, d => d.ServiceType == typeof(AdminBranchEndpoint)).ImplementationInstance!;
        Assert.Equal(("/adminkit_mcp", "AdminKit.Mcp", "AdminKit.Mcp"), (registration.Pattern, registration.Scheme, registration.Policy));

        // No Configure<HttpServerTransportOptions> from AdminKit: a host SessionMode is never overridden.
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IConfigureOptions<ModelContextProtocol.AspNetCore.HttpServerTransportOptions>) && d.ImplementationInstance is not null);
    }

    [Fact]
    public void The_policy_names_only_the_bearer_scheme_and_requires_an_authenticated_user()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddMcp();
        using var provider = services.BuildServiceProvider();

        var policy = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.GetPolicy(AdminMcpAuthentication.Policy)!;

        Assert.Equal(["AdminKit.Mcp"], policy.AuthenticationSchemes);
        Assert.Contains(policy.Requirements, r => r is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public void The_module_has_a_reserved_prefix_ID_and_two_permissions_granted_to_no_role()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => o.UseSqlite("Data Source=unused.db")).AddMcp();
        using var provider = services.BuildServiceProvider();

        var catalog = provider.GetRequiredService<AdminModuleCatalog>();
        var module = Assert.Single(catalog.Modules, m => m.Id == "adminkit_mcp");
        Assert.Equal("MCP", module.DisplayName);
        var permissions = catalog.Permissions.Where(p => p.Name.StartsWith("adminkit_mcp.", StringComparison.Ordinal)).ToDictionary(p => p.Name);
        Assert.Equal(["adminkit_mcp.tokens.manage", "adminkit_mcp.use"], permissions.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(AdminBuiltInRoles.None, permissions["adminkit_mcp.use"].GrantTo);
        Assert.False(permissions["adminkit_mcp.use"].Sensitive);
        Assert.Equal(AdminBuiltInRoles.None, permissions["adminkit_mcp.tokens.manage"].GrantTo);
        Assert.True(permissions["adminkit_mcp.tokens.manage"].Sensitive);
        Assert.Empty(catalog.Errors);
        Assert.NotNull(provider.GetRequiredService<AdminPermissionRegistry>());
    }
}
