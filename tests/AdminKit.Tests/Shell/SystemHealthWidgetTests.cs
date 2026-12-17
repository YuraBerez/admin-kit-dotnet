using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AdminKit.Tests.Shell;

public sealed class SystemHealthWidgetTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();
    private readonly MemoryCache _memory = new(new MemoryCacheOptions());
    private readonly ServiceCollection _host = new();

    public SystemHealthWidgetTests()
    {
        AdminState.Set(Principals.Admin(_admin, mfa: true));
        Grants.Custom(_admin, AdminKitPermissions.SystemHealth);
        Services.AddSingleton<IMemoryCache>(_memory);
        Services.AddSingleton<AdminWidgetCache>();
        Services.AddScoped<AdminHealthReader>();
    }

    private static readonly TimeSpan Slow = TimeSpan.FromMinutes(5);

    private void UseChecks(Action<IHealthChecksBuilder>? configure)
    {
        if (configure is not null)
        {
            configure(_host.AddLogging().AddHealthChecks());
            var provider = _host.BuildServiceProvider();
            Services.AddSingleton(provider.GetRequiredService<HealthCheckService>());
        }
    }

    private IRenderedComponent<SystemHealthWidget> RenderWidget() =>
        Render<SystemHealthWidget>(p => p.AddCascadingValue(new AdminWidgetContext("system.health", TimeZoneInfo.Utc, new Dictionary<string, object?>())));

    [Fact]
    public void Shows_each_check_with_status_duration_and_description_and_the_version_after_the_load()
    {
        UseChecks(b => b
            .AddCheck("database", () => HealthCheckResult.Healthy("Connected"))
            .AddCheck("queue", () => HealthCheckResult.Degraded("Backlog is high"))
            .AddCheck("mail", () => HealthCheckResult.Unhealthy("No answer", new InvalidOperationException("secret connection string"))));

        var widget = RenderWidget();

        widget.WaitForAssertion(() => Assert.Equal(3, widget.FindAll(".adminkit-health-entry").Count));
        var entries = widget.FindAll(".adminkit-health-entry");
        Assert.Equal(["database", "mail", "queue"], entries.Select(e => e.GetAttribute("data-adminkit-health")));
        Assert.Equal("Healthy", entries[0].QuerySelector(".adminkit-health-status")!.TextContent);
        Assert.Contains("adminkit-health-healthy", entries[0].QuerySelector(".adminkit-health-status")!.ClassName, StringComparison.Ordinal);
        Assert.Equal("Unhealthy", entries[1].QuerySelector(".adminkit-health-status")!.TextContent);
        Assert.Equal("Degraded", entries[2].QuerySelector(".adminkit-health-status")!.TextContent);
        Assert.Equal("Connected", entries[0].QuerySelector(".adminkit-health-description")!.TextContent);
        Assert.Matches(@"^\d+ ms$", entries[0].QuerySelector(".adminkit-health-duration")!.TextContent);
        Assert.Equal("Unhealthy", widget.Find(".adminkit-health-summary .adminkit-health-status").TextContent);
        Assert.Equal($"AdminKit {AdminKitInfo.Version}", widget.Find(".adminkit-health-version").TextContent);

        // Never the exception text.
        Assert.DoesNotContain("secret connection string", widget.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", widget.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Shows_the_loading_state_while_a_slow_check_runs_and_the_page_does_not_wait()
    {
        var release = new TaskCompletionSource();
        UseChecks(b => b.AddAsyncCheck("slow", async () =>
        {
            await release.Task;
            return HealthCheckResult.Healthy();
        }));

        var widget = RenderWidget();

        Assert.NotEmpty(widget.FindAll(".adminkit-state-loading"));
        Assert.Empty(widget.FindAll(".adminkit-health-entry"));

        release.SetResult();
        widget.WaitForAssertion(() => Assert.Single(widget.FindAll(".adminkit-health-entry")));
    }

    [Fact]
    public void A_check_that_does_not_end_in_time_shows_the_error_text_without_details()
    {
        UseChecks(b => b.AddAsyncCheck("stuck", async () =>
        {
            await new TaskCompletionSource().Task; // ignores the token
            return HealthCheckResult.Healthy();
        }));
        Services.AddScoped(sp => new AdminHealthReader(sp, sp.GetRequiredService<IAdminAuthorization>(), sp.GetRequiredService<AdminWidgetCache>()) { Timeout = TimeSpan.FromMilliseconds(100) });

        var widget = RenderWidget();

        widget.WaitForAssertion(() => Assert.NotEmpty(widget.FindAll(".adminkit-state-error")), TimeSpan.FromSeconds(10));
        Assert.Contains("did not finish in time", widget.Find(".adminkit-state-text").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("TimeoutException", widget.Markup, StringComparison.Ordinal);
        Assert.Contains("AdminKit", widget.Find(".adminkit-health-version").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_host_without_checks_shows_the_empty_text()
    {
        UseChecks(_ => { });

        var widget = RenderWidget();

        widget.WaitForAssertion(() => Assert.Contains("no health checks", widget.Find(".adminkit-state-empty").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_result_is_cached_for_a_short_time()
    {
        var runs = 0;
        UseChecks(b => b.AddCheck("counter", () =>
        {
            Interlocked.Increment(ref runs);
            return HealthCheckResult.Healthy();
        }));
        var reader = Services.GetRequiredService<AdminHealthReader>();

        await reader.ReadAsync("system.health");
        var second = await reader.ReadAsync("system.health");

        Assert.Equal(1, runs);
        Assert.Single(second.Entries);
    }

    [Fact]
    public async Task Without_the_permission_nothing_runs()
    {
        var runs = 0;
        UseChecks(b => b.AddCheck("counter", () =>
        {
            Interlocked.Increment(ref runs);
            return HealthCheckResult.Healthy();
        }));
        AdminState.Set(Principals.Admin(Guid.NewGuid()));
        var reader = Services.GetRequiredService<AdminHealthReader>();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => reader.ReadAsync("system.health"));

        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task Without_an_MFA_session_nothing_runs()
    {
        var runs = 0;
        UseChecks(b => b.AddCheck("counter", () =>
        {
            Interlocked.Increment(ref runs);
            return HealthCheckResult.Healthy();
        }));
        AdminState.Set(Principals.Admin(_admin));
        var reader = Services.GetRequiredService<AdminHealthReader>();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => reader.ReadAsync("system.health"));

        Assert.Equal(0, runs);
    }

    [Fact]
    public void A_long_description_is_shortened()
    {
        UseChecks(b => b.AddCheck("wordy", () => HealthCheckResult.Healthy(new string('x', 500))));

        var widget = RenderWidget();

        widget.WaitForAssertion(() => Assert.Equal(201, widget.Find(".adminkit-health-description").TextContent.Length));
    }

    [Fact]
    public void The_dashboard_hides_the_widget_when_the_host_has_no_health_checks()
    {
        Services.AddSingleton<IAdminWidgetAvailability>(new AdminHealthAvailability("system.health"));
        Assert.False(AdminHealthReader.IsAvailable(Services));

        Assert.Empty(Render<Dashboard>().FindAll("[data-adminkit-widget]"));
    }

    [Fact]
    public async Task The_health_widget_is_hidden_through_the_availability_mechanism()
    {
        var availability = new AdminHealthAvailability("system.health");

        Assert.Equal("system.health", availability.WidgetId);
        Assert.False(await availability.IsAvailableAsync(Services, CancellationToken.None));
    }

    [Fact]
    public void The_dashboard_shows_the_widget_when_the_host_registers_health_checks()
    {
        UseChecks(b => b.AddCheck("database", () => HealthCheckResult.Healthy()));

        var dashboard = Render<Dashboard>();

        Assert.Equal(["system.health"], dashboard.FindAll("[data-adminkit-widget]").Select(w => w.GetAttribute("data-adminkit-widget")));
        Assert.Equal("System health", dashboard.Find(".adminkit-widget-title").TextContent.Trim());
        dashboard.WaitForAssertion(() => Assert.Single(dashboard.FindAll(".adminkit-health-entry")));
    }

    [Fact]
    public void The_built_in_module_registers_the_widget_with_its_own_permission_and_a_stable_ID()
    {
        var catalog = ModuleKit.Build();

        var health = Assert.Single(catalog.Widgets, w => w.Id == "system.health");
        Assert.Equal(AdminKitPermissions.SystemHealth, health.Widget.Permission);
        Assert.Equal(typeof(SystemHealthWidget), health.Widget.Component);
    }
}
