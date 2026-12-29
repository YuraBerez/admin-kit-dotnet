using System.Net;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.TestModule;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.Logging;

namespace AdminKit.IntegrationTests.Modules;

/// <summary>Dashboard widgets and user tabs through the real test host: start checks, permission, order and error isolation.</summary>
public sealed class ModuleSlotTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Slots = "slots.read";

    [Fact]
    public void Invalid_tabs_and_widgets_stop_the_start_with_every_problem()
    {
        using var host = new TestHostFactory(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:AdminKit"] = "Host=localhost;Database=unused",
                ["AdminKit:SkipAuditStartCheck"] = "true",
            },
            services => services.AddAdminModule(new Module("bad", b => b
                .AddPermission("bad.read", "Read", AdminBuiltInRoles.None)
                .AddDashboardWidget<LastWidget>("Unknown", "bad.unknown")
                .AddDashboardWidget<RoutableWidget>("Routable", "bad.read")
                .AddDashboardWidget<FailingWidget>(" ", "bad.read")
                .AddUserTab<NoUserTab>("No user", "bad.read")
                .AddUserTab<UserTab>("Type", "bad.read", userType: "Customer"))));

        var message = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => host.CreateClient().Dispose()).Message;

        Assert.Contains($"the dashboard widget {typeof(LastWidget).FullName} needs the permission 'bad.unknown', which is not registered.", message, StringComparison.Ordinal);
        Assert.Contains($"the dashboard widget {typeof(RoutableWidget).FullName} is routable ([Route]).", message, StringComparison.Ordinal);
        Assert.Contains($"the dashboard widget {typeof(FailingWidget).FullName} has no title.", message, StringComparison.Ordinal);
        Assert.Contains($"the user tab {typeof(NoUserTab).FullName} has no public [Parameter] property 'User'", message, StringComparison.Ordinal);
        Assert.Contains($"the user tab {typeof(UserTab).FullName} has the user type 'Customer', which is not valid.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_options_with_an_unknown_widget_a_bad_zone_or_a_bad_cache_time_stop_the_start()
    {
        using var host = new TestHostFactory(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:AdminKit"] = "Host=localhost;Database=unused",
                ["AdminKit:SkipAuditStartCheck"] = "true",
            },
            services => services.Configure<AdminKitOptions>(o =>
            {
                o.Dashboard.TimeZone = "Nowhere/Land";
                o.Dashboard.CacheDuration = TimeSpan.FromHours(1);
                o.Dashboard.Widget("module.nope", w => w.Enabled = false);
            }));

        var message = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => host.CreateClient().Dispose()).Message;

        Assert.Contains("Dashboard.TimeZone 'Nowhere/Land'", message, StringComparison.Ordinal);
        Assert.Contains("Dashboard.CacheDuration", message, StringComparison.Ordinal);
        Assert.Contains("Dashboard.Widget('module.nope') names no widget. Known widget IDs:", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_host_options_disable_reorder_and_resize_keyed_widgets_on_the_dashboard()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        await using var host = PipelineHost.Create("plain", connectionString: db, services: s =>
        {
            s.AddAdminModule(new Module("slots", b => b
                .AddPermission(Slots, "Read slots", AdminBuiltInRoles.None)
                .AddKeyedDashboardWidget<LastWidget>("last", "Last", Slots, order: 1)
                .AddKeyedDashboardWidget<FailingWidget>("failing", "Failing", Slots, order: 2)));
            s.Configure<AdminKitOptions>(o => o.Dashboard
                .Widget("slots.failing", w => w.Enabled = false)
                .Widget("slots.last", w => w.Width = AdminWidgetWidth.Full));
        });
        using var client = host.Client();

        var html = await DashboardAsync(host, client, await RoleRows.AdminWithAsync(db, Slots));

        Assert.Contains("data-adminkit-widget=\"slots.last\"", html, StringComparison.Ordinal);
        Assert.Contains("Last widget content", html, StringComparison.Ordinal);
        Assert.DoesNotContain("slots.failing", html, StringComparison.Ordinal);
        Assert.DoesNotContain("This part could not be shown.", html, StringComparison.Ordinal);
        Assert.Contains("mud-grid-item-md-12", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dashboard_renders_the_allowed_widgets_in_order_and_isolates_a_failing_widget()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        await using var host = PipelineHost.Create("plain", connectionString: db, testModule: true, services: s => s.AddAdminModule(new Module("slots", b => b
            .AddPermission(Slots, "Read slots", AdminBuiltInRoles.None)
            .AddDashboardWidget<LastWidget>("Last", Slots, order: 5)
            .AddDashboardWidget<FailingWidget>("Failing", Slots, order: -1))));
        using var client = host.Client();

        var all = await DashboardAsync(host, client, await RoleRows.AdminWithAsync(db, TestModulePermissions.Read, Slots));
        var moduleOnly = await DashboardAsync(host, client, await RoleRows.AdminWithAsync(db, TestModulePermissions.Read));
        var none = await DashboardAsync(host, client, Guid.NewGuid());

        // Order: Failing (-1), the test module widget (0), Last (5). The failing widget shows the
        // general text; the page and the other widgets render.
        Assert.Equal([typeof(FailingWidget), typeof(ModuleWidget), typeof(LastWidget)], Widgets(all));
        Assert.Contains("This part could not be shown.", all, StringComparison.Ordinal);
        Assert.Contains("Module widget content", all, StringComparison.Ordinal);
        Assert.Contains("Last widget content", all, StringComparison.Ordinal);
        Assert.DoesNotContain("widget failed on purpose", all, StringComparison.Ordinal);
        Assert.Contains(host.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("module 'slots'", StringComparison.Ordinal));

        // A widget without its permission is not rendered at all.
        Assert.Equal([typeof(ModuleWidget)], Widgets(moduleOnly));
        Assert.DoesNotContain("This part could not be shown.", moduleOnly, StringComparison.Ordinal);
        Assert.Empty(Widgets(none));
        Assert.Contains("No widgets yet.", none, StringComparison.Ordinal);
    }

    private static async Task<string> DashboardAsync(TestHostFactory host, HttpClient client, Guid admin)
    {
        using var response = await client.GetAsync("/admin/", host.AdminCookie(admin, mfa: true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    // Widget IDs: <module id>.<registration position> (test module: ModuleWidget 0; slots: Last 0, Failing 1).
    private static List<Type> Widgets(string html) =>
        [.. new[] { (typeof(FailingWidget), "slots.1"), (typeof(ModuleWidget), "module.0"), (typeof(LastWidget), "slots.0") }
            .Select(w => (Type: w.Item1, At: html.IndexOf($"data-adminkit-widget=\"{w.Item2}\"", StringComparison.Ordinal)))
            .Where(w => w.At >= 0)
            .OrderBy(w => w.At)
            .Select(w => w.Type)];

    private sealed class Module(string id, Action<IAdminModuleBuilder> configure) : IAdminModule
    {
        public string Id => id;

        public string DisplayName => "Slots";

        public void Configure(IAdminModuleBuilder builder) => configure(builder);
    }
}

/// <summary>A widget with a fixed text.</summary>
public sealed class LastWidget : ComponentBase
{
    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddMarkupContent(0, "<p>Last widget content</p>");
    }
}

/// <summary>A widget that throws in <c>OnInitialized</c>.</summary>
public sealed class FailingWidget : ComponentBase
{
    /// <inheritdoc />
    protected override void OnInitialized() => throw new InvalidOperationException("widget failed on purpose");
}

/// <summary>Not a valid slot: it has a route.</summary>
[Route("/bad/widget")]
public sealed class RoutableWidget : ComponentBase;

/// <summary>Not a valid tab: no <c>User</c> parameter.</summary>
public sealed class NoUserTab : ComponentBase;

/// <summary>A valid tab component.</summary>
public sealed class UserTab : ComponentBase
{
    /// <summary>The user.</summary>
    [Parameter]
    public AdminUserRef User { get; set; } = default!;
}
