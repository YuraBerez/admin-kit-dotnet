using AdminKit.Data;
using AdminKit.Modules;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Database.Tests;

/// <summary>The own dashboard layout of an admin on one provider (ADR-0017).</summary>
public abstract class DashboardLayoutSuite(IAdminDatabase database)
{
    [Fact]
    public async Task Save_and_load_keep_the_order_and_the_hidden_state_of_the_own_admin_only()
    {
        using var host = await HostAsync();
        var (first, second) = (await host.CreateAdminAsync("one@example.com"), await host.CreateAdminAsync("two@example.com"));

        await Service(host, first).SaveAsync([("layout.2", false), ("layout.0", true), ("layout.1", false)]);
        await Service(host, second).SaveAsync([("layout.1", true)]);

        var mine = await Service(host, first).LoadAsync();
        Assert.Equal([("layout.2", false, 0), ("layout.0", true, 1), ("layout.1", false, 2)], mine.OrderBy(r => r.Position).Select(r => (r.WidgetId, r.Hidden, r.Position!.Value)));
        Assert.Equal([("layout.1", true)], (await Service(host, second).LoadAsync()).Select(r => (r.WidgetId, r.Hidden)));
    }

    [Fact]
    public async Task A_second_save_replaces_the_rows_of_the_listed_widgets_and_keeps_the_other_rows()
    {
        using var host = await HostAsync();
        var admin = await host.CreateAdminAsync();
        await Service(host, admin).SaveAsync([("layout.0", true), ("layout.1", false), ("layout.2", true)]);

        // The admin lost the permission for layout.2 and saw only two widgets in edit mode.
        await Service(host, admin).SaveAsync([("layout.1", false), ("layout.0", false)]);

        var rows = (await Service(host, admin).LoadAsync()).ToDictionary(r => r.WidgetId);
        Assert.Equal(3, rows.Count);
        Assert.False(rows["layout.0"].Hidden);
        Assert.Equal(1, rows["layout.0"].Position);
        Assert.True(rows["layout.2"].Hidden);
    }

    [Fact]
    public async Task A_save_deletes_rows_of_widgets_that_no_longer_exist()
    {
        using var host = await HostAsync();
        var admin = await host.CreateAdminAsync();
        await host.InUnitAsync(async (c, ct) =>
        {
            c.DashboardPreferences.Add(new AdminDashboardPreference { AdminId = admin, WidgetId = "removed.9", Hidden = true, UpdatedAt = DateTimeOffset.UtcNow });
            return await c.SaveChangesAsync(ct);
        });

        await Service(host, admin).SaveAsync([("layout.0", false)]);

        Assert.Equal(["layout.0"], (await Service(host, admin).LoadAsync()).Select(r => r.WidgetId));
    }

    [Fact]
    public async Task Reset_deletes_only_the_rows_of_the_own_admin()
    {
        using var host = await HostAsync();
        var (first, second) = (await host.CreateAdminAsync("one@example.com"), await host.CreateAdminAsync("two@example.com"));
        await Service(host, first).SaveAsync([("layout.0", true)]);
        await Service(host, second).SaveAsync([("layout.0", true)]);

        await Service(host, first).ResetAsync();

        Assert.Empty(await Service(host, first).LoadAsync());
        Assert.Single(await Service(host, second).LoadAsync());
    }

    [Fact]
    public async Task A_failure_in_the_unit_rolls_the_whole_save_back()
    {
        using var host = await HostAsync();
        var admin = await host.CreateAdminAsync();
        await Service(host, admin).SaveAsync([("layout.0", true)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Get<AdminUnitOfWork>().ExecuteAsync<int>(async ct =>
        {
            await Service(host, admin).SaveAsync([("layout.0", false), ("layout.1", true)], ct);
            throw new InvalidOperationException("fail");
        }));

        var rows = await Service(host, admin).LoadAsync();
        Assert.Equal([("layout.0", true)], rows.Select(r => (r.WidgetId, r.Hidden)));
    }

    [Fact]
    public async Task Deleting_the_admin_deletes_the_rows()
    {
        using var host = await HostAsync();
        var admin = await host.CreateAdminAsync();
        await Service(host, admin).SaveAsync([("layout.0", true)]);

        await host.InUnitAsync((c, ct) => c.Admins.Where(a => a.Id == admin).ExecuteDeleteAsync(ct));

        await using var context = await host.ContextAsync();
        Assert.Empty(await context.DashboardPreferences.ToListAsync());
    }

    [Fact]
    public async Task A_system_actor_has_no_layout_to_load_and_cannot_save()
    {
        using var host = await HostAsync();
        var service = new AdminDashboardPreferences(new LayoutContext(AdminActor.System("cli")), host.Get<AdminUnitOfWork>(), host.Get<AdminDbContextFactory>(), host.Get<AdminModuleCatalog>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminDashboardPreferences>.Instance);

        Assert.Empty(await service.LoadAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync([("layout.0", true)]));
    }

    private Task<DatabaseHost> HostAsync() => DatabaseHost.CreateAsync(database, extend: (_, adminKit) => adminKit.AddModule<LayoutModule>());

    private static AdminDashboardPreferences Service(DatabaseHost host, Guid admin) =>
        new(new LayoutContext(new AdminActor(admin.ToString(), "Admin", AdminActorKind.Admin)), host.Get<AdminUnitOfWork>(), host.Get<AdminDbContextFactory>(), host.Get<AdminModuleCatalog>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<AdminDashboardPreferences>.Instance);

    private sealed class LayoutContext(AdminActor actor) : IAdminContext
    {
        public AdminActor Actor => actor;

        public bool IsMfaSession => true;

        public System.Net.IPAddress? RemoteIp => null;

        public string CorrelationId => "test";
    }

    private sealed class LayoutModule : IAdminModule
    {
        public string Id => "layout";

        public string DisplayName => "Layout";

        public void Configure(IAdminModuleBuilder builder) => builder
            .AddPermission("layout.read", "Read", AdminBuiltInRoles.None)
            .AddDashboardWidget<WidgetA>("A", "layout.read")
            .AddDashboardWidget<WidgetB>("B", "layout.read")
            .AddDashboardWidget<WidgetC>("C", "layout.read");
    }

    private sealed class WidgetA : ComponentBase;

    private sealed class WidgetB : ComponentBase;

    private sealed class WidgetC : ComponentBase;
}
