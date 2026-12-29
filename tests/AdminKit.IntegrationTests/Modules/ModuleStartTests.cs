using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.TestModule;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Modules;

/// <summary>Module start checks through the real test host, and the test module as a real module.</summary>
public sealed class ModuleStartTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public void A_page_without_AdminPermission_and_a_page_on_a_built_in_route_stop_the_start()
    {
        // V18 (merged scanner) and V9 (clash with the built-in /login), plus V8 for the route outside /bad.
        using var host = Host(new Module("bad", b => b.AddPermission("bad.read", "Read", AdminBuiltInRoles.None).AddPages(typeof(BadNoPermissionPage).Assembly)));

        var message = StartError(host);

        Assert.Contains($"{typeof(BadNoPermissionPage).FullName} ('/bad/none') has no [AdminPermission", message, StringComparison.Ordinal);
        Assert.Contains($"The route '/login' of {typeof(BadLoginPage).FullName} clashes with the route '/login' of AdminKit.Shell.Login", message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddPages_with_the_host_application_assembly_stops_the_start()
    {
        using var host = Host(new Module("host", b => b.AddPages(typeof(TestHost.Program).Assembly)));

        Assert.Contains("AddPages(AdminKit.TestHost) is not allowed", StartError(host), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("roles")]
    [InlineData("login")]
    public void A_host_module_with_a_reserved_ID_stops_the_start(string id)
    {
        using var host = Host(new Module(id, _ => { }));

        Assert.Contains($"the module ID '{id}' is reserved by AdminKit", StartError(host), StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_that_registers_its_own_IAdminAuthorization_stops_the_start()
    {
        using var host = Host(new Module("lax", b => b.Services.AddScoped<IAdminAuthorization, AllowAll>()));

        var message = StartError(host);

        Assert.Contains($"The service {typeof(IAdminAuthorization).FullName} was replaced by {typeof(AllowAll).FullName}", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_menu_shows_the_test_module_pages_that_the_admin_may_open()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        await using var host = PipelineHost.Create("plain", connectionString: db, testModule: true);
        using var client = host.Client();
        var admin = await RoleRows.AdminWithAsync(db, TestModulePermissions.Read);

        using var response = await client.GetAsync("/admin/", host.AdminCookie(admin, mfa: true));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("href=\"module/read\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"module/secret\"", html, StringComparison.Ordinal);
        Assert.Contains("Test module", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_hook_is_gone_and_the_test_module_is_a_real_module()
    {
        Assert.DoesNotContain(typeof(AdminModuleCatalog).Assembly.GetTypes(), t => t.Name == "AdminKitTestModule");
        Assert.True(typeof(IAdminModule).IsAssignableFrom(typeof(TestAdminModule)));
    }

    private static TestHostFactory Host(IAdminModule module) => new(
        new Dictionary<string, string?>
        {
            ["ConnectionStrings:AdminKit"] = "Host=localhost;Database=unused",
            ["AdminKit:SkipAuditStartCheck"] = "true",
        },
        services => services.AddAdminModule(module));

    private static string StartError(TestHostFactory host) =>
        Assert.ThrowsAny<Exception>(() => host.CreateClient().Dispose()) switch
        {
            Microsoft.Extensions.Options.OptionsValidationException e => string.Join(Environment.NewLine, e.Failures),
            var e => e.ToString(),
        };

    private sealed class Module(string id, Action<IAdminModuleBuilder> configure) : IAdminModule
    {
        public string Id => id;

        public string DisplayName => "Test";

        public void Configure(IAdminModuleBuilder builder) => configure(builder);
    }

    private sealed class AllowAll : IAdminAuthorization
    {
        public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

/// <summary>A page assembly fixture: pages of this assembly break module rules on purpose.</summary>
public abstract class BadPageBase : ComponentBase
{
    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder) => ArgumentNullException.ThrowIfNull(builder);
}

/// <summary>No [AdminPermission] (V18).</summary>
[Route("/bad/none")]
public sealed class BadNoPermissionPage : BadPageBase;

/// <summary>The route of the built-in sign-in page (V9).</summary>
[Route("/login")]
[AdminPermission("bad.read")]
public sealed class BadLoginPage : BadPageBase;
