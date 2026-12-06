using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Security;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using FakeAuthorization = AdminKit.Tests.Users.FakeAuthorization;

namespace AdminKit.Tests.Entities;

/// <summary>The service rules of restore, the deleted rows and the export, before any database call.</summary>
public sealed class AdminEntityServiceActionTests
{
    private static readonly Guid AdminId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    [Fact]
    public async Task Restore_needs_a_named_soft_delete_filter_an_id_and_a_reason_before_any_check()
    {
        await using var plain = Kit(e => e.SoftDelete(p => p.DeletedAt));
        await using var named = Kit(e => e.SoftDelete(p => p.DeletedAt, "SoftDelete"));
        var (service, authorization, _) = Service(plain);
        var (namedService, namedAuthorization, _) = Service(named);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RestoreAsync(plain.Catalog.Find("item")!, "7", "mistake"));
        await Assert.ThrowsAsync<ArgumentException>(() => namedService.RestoreAsync(named.Catalog.Find("item")!, "7", " "));
        await Assert.ThrowsAsync<ArgumentException>(() => namedService.RestoreAsync(named.Catalog.Find("item")!, string.Empty, "mistake"));
        Assert.Empty(authorization.Checks);
        Assert.Empty(namedAuthorization.Checks);
    }

    [Fact]
    public async Task Restore_checks_read_and_delete_in_a_unit_of_work()
    {
        await using var kit = Kit(e => e.SoftDelete(p => p.DeletedAt, "SoftDelete"));
        var (service, authorization, unitOfWork) = Service(kit);
        authorization.UnitOfWork = unitOfWork;
        authorization.Allowed.Add("entities.item.read");

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.RestoreAsync(kit.Catalog.Find("item")!, "7", "mistake"));

        Assert.Equal(["entities.item.read", "entities.item.delete"], authorization.CheckedInUnit);
    }

    [Fact]
    public async Task The_deleted_rows_need_a_named_filter_and_the_delete_permission()
    {
        await using var plain = Kit(e => e.SoftDelete(p => p.DeletedAt));
        await using var named = Kit(e => e.SoftDelete(p => p.DeletedAt, "SoftDelete"));
        var (service, _, _) = Service(plain);
        var (namedService, authorization, _) = Service(named);
        authorization.Allowed.Add("entities.item.read");

        await Assert.ThrowsAsync<ArgumentException>(() => service.SearchAsync(plain.Catalog.Find("item")!, new AdminEntityQuery { Deleted = true }));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => namedService.SearchAsync(named.Catalog.Find("item")!, new AdminEntityQuery { Deleted = true }));
        Assert.Equal(["entities.item.read", "entities.item.delete"], authorization.Checks);
    }

    [Fact]
    public async Task An_export_ticket_needs_the_export_operation_a_valid_query_and_read_and_export_in_a_unit()
    {
        await using var readOnly = Kit();
        await using var kit = Kit(e =>
        {
            e.Operations |= AdminEntityOperations.Export;
            e.SoftDelete(p => p.DeletedAt, "SoftDelete");
        });
        var (readOnlyService, _, _) = Service(readOnly);
        var (service, authorization, unitOfWork) = Service(kit);
        authorization.UnitOfWork = unitOfWork;
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnlyService.PrepareExportAsync(readOnly.Catalog.Find("item")!, new AdminEntityQuery()));
        await Assert.ThrowsAsync<ArgumentException>(() => service.PrepareExportAsync(item, new AdminEntityQuery { SortBy = "secret" }));
        Assert.Empty(authorization.Checks);

        authorization.Allowed.Add("entities.item.read");
        authorization.Denial = AdminForbiddenReason.MfaRequired;
        var denied = await Assert.ThrowsAsync<AdminForbiddenException>(() => service.PrepareExportAsync(item, new AdminEntityQuery()));
        Assert.Equal(AdminForbiddenReason.MfaRequired, denied.Reason);

        authorization.Allowed.Add("entities.item.export");
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.PrepareExportAsync(item, new AdminEntityQuery { Deleted = true }));
        var ticket = await service.PrepareExportAsync(item, new AdminEntityQuery { Search = "lamp" });

        Assert.Equal(
            ["entities.item.read", "entities.item.export", "entities.item.read", "entities.item.export", "entities.item.delete", "entities.item.read", "entities.item.export"],
            authorization.CheckedInUnit);
        var taken = kit.Services.GetRequiredService<AdminEntityExportTickets>().Take(ticket, "item", Principal());
        Assert.Equal("lamp", taken!.Query.Search);
    }

    [Fact]
    public async Task An_export_checks_the_permissions_again_before_the_first_byte()
    {
        await using var kit = Kit(e => e.Operations |= AdminEntityOperations.Export);
        var (service, authorization, _) = Service(kit);
        authorization.Allowed.Add("entities.item.read");
        var started = false;
        using var output = new MemoryStream();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ExportAsync(kit.Catalog.Find("item")!, new AdminEntityQuery(), output, () => started = true));

        Assert.False(started);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task The_scope_guard_of_an_action_target_needs_read_and_a_valid_id()
    {
        await using var kit = Kit();
        var (service, authorization, _) = Service(kit);

        Assert.False(await service.InScopeAsync(kit.Catalog.Find("item")!, string.Empty));
        Assert.Empty(authorization.Checks);
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.InScopeAsync(kit.Catalog.Find("item")!, "7"));
    }

    private static EntityTestKit Kit(Action<AdminEntityOptions<ShopItem>>? configure = null) => EntityTestKit.Items(e =>
    {
        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Delete;
        e.Column(p => p.Name).Sort();
        e.Column(p => p.Secret).Sensitive();
        configure?.Invoke(e);
    });

    private static ClaimsPrincipal Principal() =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, AdminId.ToString()), new Claim(AdminClaims.Stamp, "stamp-1")], AdminKitAuthentication.Scheme));

    private static (AdminEntityService Service, FakeAuthorization Authorization, FakeUnitOfWork UnitOfWork) Service(EntityTestKit kit)
    {
        Assert.Empty(kit.StartErrors());
        var unitOfWork = new FakeUnitOfWork();
        var state = new AdminAuthenticationState();
        state.Set(Principal());
        var service = new AdminEntityService(
            kit.Authorization,
            unitOfWork,
            kit.Services.GetRequiredService<AdminEntityValues>(),
            new AdminContext(state),
            kit.Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            kit.Services.GetRequiredService<AdminEntityExportTickets>(),
            NullLogger<AdminEntityService>.Instance);
        return (service, kit.Authorization, unitOfWork);
    }
}
