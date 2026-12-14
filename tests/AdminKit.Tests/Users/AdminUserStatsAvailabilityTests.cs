using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

public sealed class AdminUserStatsAvailabilityTests
{
    private static AdminUserStatsAvailability Check(UserTestKit kit, AdminUserStatsParts needs) =>
        new("users.customer.x", new AdminUserStatsWidget(kit.Type("customer"), AdminUserStatsKinds.Blocked, needs));

    [Fact]
    public async Task A_widget_shows_when_the_store_supports_all_its_parts()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.StatsParts = AdminUserStatsParts.Blocked;

        Assert.True(await Check(kit, AdminUserStatsParts.Blocked).IsAvailableAsync(kit.Circuit.ServiceProvider, CancellationToken.None));
    }

    [Fact]
    public async Task A_dashboard_scope_has_the_admin_of_the_circuit_and_the_widget_shows()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.StatsParts = AdminUserStatsParts.Blocked;
        await using var scope = AdminWidgetAvailabilityRunner.CreateScope(kit.Services, kit.Context);

        Assert.Equal(kit.Context.Actor, scope.ServiceProvider.GetRequiredService<AdminContext>().Actor);
        Assert.True(await Check(kit, AdminUserStatsParts.Blocked).IsAvailableAsync(scope.ServiceProvider, CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_part_hides_the_widget()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.StatsParts = AdminUserStatsParts.Created;

        Assert.False(await Check(kit, AdminUserStatsParts.Blocked).IsAvailableAsync(kit.Circuit.ServiceProvider, CancellationToken.None));
    }

    [Fact]
    public async Task A_failing_store_hides_the_widget_and_the_id_is_kept()
    {
        await using var kit = new UserTestKit().AllowRead("customer");
        kit.Data.Throw = new InvalidOperationException("secret detail");
        var check = Check(kit, AdminUserStatsParts.Blocked);

        Assert.False(await check.IsAvailableAsync(kit.Circuit.ServiceProvider, CancellationToken.None));
        Assert.Equal("users.customer.x", check.WidgetId);
    }

    [Fact]
    public async Task The_users_module_registers_one_check_for_each_user_widget()
    {
        await using var kit = new UserTestKit();
        var widgets = kit.Services.GetRequiredService<AdminModuleCatalog>().Widgets.Where(w => w.Widget.UserStats is not null).Select(w => w.Id).Order(StringComparer.Ordinal);
        var checks = kit.Services.GetServices<IAdminWidgetAvailability>().Select(c => c.WidgetId).Where(id => id.StartsWith("users.", StringComparison.Ordinal)).Order(StringComparer.Ordinal);

        Assert.Equal(widgets, checks);
    }
}
