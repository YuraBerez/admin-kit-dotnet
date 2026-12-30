using AdminKit.Components;
using AdminKit.Entities;
using AdminKit.Security;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Entities;

/// <summary>A host service that an option source reads from its scope.</summary>
public sealed class SkuCatalog
{
    public List<string> Skus { get; } = ["L-1", "L-2"];

    public int Calls { get; set; }
}

/// <summary>
/// The select field and the status-chip column of the entity builder without a database: the registration, the start
/// checks, the text and the tone of a value, and the option check of the service (static options and a source).
/// </summary>
public sealed class AdminEntitySelectTests
{
    private static AdminEntityCatalog Build(Action<AdminEntityOptions<ShopItem>> configure)
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.Column(p => p.Name);
        configure(options);
        return AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopItem>("item", options)], []);
    }

    private static async Task<IEnumerable<AdminEntityOption<string?>>> SkusAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var catalog = services.GetRequiredService<SkuCatalog>();
        catalog.Calls++;
        return [.. catalog.Skus.Select(s => new AdminEntityOption<string?>(s, "SKU " + s)), new AdminEntityOption<string?>(null, "null is left out"), new AdminEntityOption<string?>("L-1", "a repeat is left out")];
    }

    [Fact]
    public void The_builder_keeps_the_options_and_the_chips_and_a_column_and_a_field_with_one_key_share_them()
    {
        var catalog = Build(e =>
        {
            e.Column(p => p.Status).Filter().Chip(ShopStatus.Active, AdminStatusTone.Success, "Live").ChipDefault(AdminStatusTone.Warning);
            e.Column(p => p.Secret).Filter();
            e.Field(p => p.Status).Option(ShopStatus.Draft, "Draft").Option(ShopStatus.Active, "Live");
            e.Field(p => p.Secret).Option("a", "A").Option("b", "B").NoneOption("Nothing");
        });

        Assert.Empty(catalog.Errors);
        var item = catalog.Find("item")!;
        Assert.Equal([ShopStatus.Draft, ShopStatus.Active], item.Field("status")!.Select!.Static.Select(c => c.Value));
        Assert.Same(item.Field("status")!.Select, item.Column("status")!.Select);
        Assert.Same(item.Column("status")!.Chips, item.Field("status")!.Chips);
        Assert.Equal(AdminStatusTone.Warning, item.Column("status")!.Chips!.DefaultTone);
        Assert.Equal("Nothing", item.Field("secret")!.Select!.NoneLabel);

        // A text column with options filters on the exact value, not "contains".
        Assert.Equal(AdminFilterKind.Exact, item.Column("secret")!.FilterKind);
        Assert.True(item.Column("secret")!.HasChoices);
        Assert.False(item.Column("name")!.HasChoices);
    }

    [Fact]
    public void Wrong_option_and_chip_calls_are_start_errors()
    {
        var catalog = Build(e =>
        {
            e.Column(p => p.Status).Chip(ShopStatus.Active, AdminStatusTone.Success).Chip(ShopStatus.Active, AdminStatusTone.Error).Chip(ShopStatus.Draft, (AdminStatusTone)9, " ");
            e.Column(p => p.Price).Filter(AdminFilterKind.Range).Chip(1m, AdminStatusTone.Neutral).ChipDefault((AdminStatusTone)7);
            e.Field(p => p.Name).Option("a", "A").Option("a", "Again").Option(null!, "None").Option("b", " ");
            e.Field(p => p.Secret).Option("a", "A").Options(SkusAsync);
            e.Field(p => p.Contact).Options(SkusAsync).Options(SkusAsync);
            e.Field(p => p.Attributes).NoneOption(" ");
            e.Field(p => p.UpdatedAt).Option(DateTimeOffset.UnixEpoch, "Epoch");
            e.Field(p => p.Place.City).Option("Berlin", "Berlin").Multiline();
        });

        var errors = string.Join(Environment.NewLine, catalog.Errors);
        Assert.Contains("Column 'status': Chip maps the value 'Active' twice.", errors, StringComparison.Ordinal);
        Assert.Contains("Column 'status': Chip has the tone 9", errors, StringComparison.Ordinal);
        Assert.Contains("Column 'status': Chip has an empty label.", errors, StringComparison.Ordinal);
        Assert.Contains("Column 'price': ChipDefault has the tone 7", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'name': Option has the value 'a' twice.", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'name': Option has a null value.", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'name': Option has an empty label.", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'secret': use Option or Options, not both", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'contact': use Option or Options, not both, and Options once.", errors, StringComparison.Ordinal);
        Assert.Contains("Field 'attributes': NoneOption has an empty label.", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_kind_rules_of_a_select_and_a_chip_column_are_checked_with_the_model()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Column(p => p.Attributes).Chip("{}", AdminStatusTone.Neutral);
            e.Column(p => p.Price).Filter(AdminFilterKind.Range).Chip(1m, AdminStatusTone.Neutral);
            e.Column(p => p.Status).Filter().Chip(ShopStatus.Active, AdminStatusTone.Success);
            e.Field(p => p.UpdatedAt).Option(DateTimeOffset.UnixEpoch, "Epoch");
            e.Field(p => p.Place.City).Option("Berlin", "Berlin").Multiline();
            e.Field(p => p.Secret).NoneOption("Nothing");
            e.Field(p => p.Status).Option(ShopStatus.Active, "Live");
        });

        var errors = string.Join(Environment.NewLine, kit.StartErrors());
        Assert.Contains("the column 'attributes' has Chip(), which is not for the kind Json.", errors, StringComparison.Ordinal);
        Assert.Contains("the column 'price' has options or chips and the filter Range.", errors, StringComparison.Ordinal);
        Assert.Contains("the field 'updated_at' has Option() or Options(), which are for text, numbers, enums and IDs only (its kind is DateTime).", errors, StringComparison.Ordinal);
        Assert.Contains("the field 'place_city' has Option() or Options() and also Reference() or Multiline().", errors, StringComparison.Ordinal);
        Assert.Contains("the field 'secret' has NoneOption() but no Option() or Options().", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("'status'", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_shows_the_chip_label_or_the_option_label_and_the_chip_tone()
    {
        await using var kit = EntityTestKit.Items(_ => { });
        var values = kit.Services.GetRequiredService<AdminEntityValues>();
        var catalog = Build(e =>
        {
            e.Column(p => p.Status).Chip(ShopStatus.Active, AdminStatusTone.Success, "Live").ChipDefault(AdminStatusTone.Warning);
            e.Column(p => p.Secret).Chip(null, AdminStatusTone.Error, "Missing").Chip("b", AdminStatusTone.Success);
            e.Field(p => p.Secret).Option("a", "Option A").Option("b", "Option B");
        });
        var item = catalog.Find("item")!;
        var status = item.Column("status")!;
        var secret = item.Column("secret")!;

        Assert.Equal("Live", values.Format(item, status, ShopStatus.Active, list: true));
        Assert.Equal("Draft", values.Format(item, status, ShopStatus.Draft, list: true));
        Assert.Equal("Option A", values.Format(item, secret, "a", list: true));
        Assert.Equal("Option B", values.Format(item, secret, "b", list: true));
        Assert.Equal("Missing", values.Format(item, secret, null, list: true));
        Assert.Equal("z", values.Format(item, secret, "z", list: true));
        Assert.Equal("Loaded", values.Format(item, item.Column("name")!, "x", list: true, choices: [new AdminEntityChoice("x", "Loaded")]));
        Assert.Equal(AdminEntityValues.MaskedText, values.Format(item, status, AdminEntityValues.Masked, list: true));

        Assert.Equal(AdminStatusTone.Success, AdminEntityValues.ChipTone(status, ShopStatus.Active));
        Assert.Equal(AdminStatusTone.Warning, AdminEntityValues.ChipTone(status, ShopStatus.Draft));
        Assert.Null(AdminEntityValues.ChipTone(status, null));
        Assert.Null(AdminEntityValues.ChipTone(status, AdminEntityValues.Masked));
        Assert.Equal(AdminStatusTone.Error, AdminEntityValues.ChipTone(secret, null));
        Assert.Null(AdminEntityValues.ChipTone(item.Column("name")!, "x"));
    }

    [Fact]
    public async Task The_service_refuses_a_value_that_is_not_an_option_after_the_permission_check_and_accepts_null_and_an_option()
    {
        await using var kit = Kit();
        var (service, authorization) = Service(kit);
        authorization.Allowed.UnionWith(["entities.item.read", "entities.item.create", "entities.item.update"]);
        var item = kit.Catalog.Find("item")!;

        var update = await service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["status"] = ShopStatus.Draft, ["secret"] = "L-9" }, null, null);
        var create = await service.CreateAsync(item, new Dictionary<string, object?> { ["name"] = "Lamp", ["price"] = 1m, ["status"] = ShopStatus.Draft }, null);
        var preview = await service.PreviewUpdateAsync(item, "7", new Dictionary<string, object?> { ["secret"] = "L-9" }, null, null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, update.Status);
        Assert.Equal(("Choose one of the options.", "not_an_option"), (update.Errors["status"], update.ErrorCodes["status"]));
        Assert.Equal("not_an_option", update.ErrorCodes["secret"]);
        Assert.Equal(["status"], create.Errors.Keys);
        Assert.Equal(["secret"], preview.Errors.Keys);
        Assert.Contains("entities.item.update", authorization.Checks);

        // An option and the none option pass the check: the write goes on to the database, which this test has not.
        await Assert.ThrowsAsync<AdminEntityException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["status"] = ShopStatus.Active, ["secret"] = "L-2" }, null, null));
        await Assert.ThrowsAsync<AdminEntityException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["secret"] = null }, null, null));
        Assert.True(kit.Services.GetRequiredService<SkuCatalog>().Calls >= 3);
    }

    [Fact]
    public async Task A_value_that_is_not_an_option_is_never_checked_without_the_permission()
    {
        await using var kit = Kit();
        var (service, authorization) = Service(kit);
        authorization.Allowed.Add("entities.item.read");
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["secret"] = "L-9" }, null, null));

        Assert.Equal(0, kit.Services.GetRequiredService<SkuCatalog>().Calls);
    }

    [Fact]
    public async Task The_choices_need_read_and_a_source_runs_in_a_scope_and_its_failure_is_an_entity_exception()
    {
        await using var kit = Kit(failing: true);
        var (service, authorization) = Service(kit);
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.ChoicesAsync(item, item.Field("status")!));
        authorization.Allowed.Add("entities.item.read");

        Assert.Equal([ShopStatus.Active], (await service.ChoicesAsync(item, item.Column("status")!)).Select(c => c.Value));
        Assert.Empty(await service.ChoicesAsync(item, item.Field("name")!));
        var failed = await Assert.ThrowsAsync<AdminEntityException>(() => service.ChoicesAsync(item, item.Field("secret")!));
        Assert.False(failed.TimedOut);
    }

    [Fact]
    public async Task A_source_gets_the_services_of_its_scope_and_leaves_out_null_and_repeated_values()
    {
        await using var kit = Kit();
        var (service, authorization) = Service(kit);
        authorization.Allowed.Add("entities.item.read");
        var item = kit.Catalog.Find("item")!;

        var choices = await service.ChoicesAsync(item, item.Field("secret")!);

        Assert.Equal([("L-1", "SKU L-1"), ("L-2", "SKU L-2")], choices.Select(c => ((string)c.Value, c.Label)));
    }

    [Fact]
    public async Task A_source_with_more_than_the_limit_of_options_fails()
    {
        var select = new AdminEntitySelect
        {
            Source = (_, _) => Task.FromResult<IReadOnlyList<AdminEntityChoice>>([.. Enumerable.Range(0, AdminEntitySelect.MaxOptions + 1).Select(i => new AdminEntityChoice(i, "n"))]),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => select.LoadAsync(new ServiceCollection().BuildServiceProvider(), CancellationToken.None));
        Assert.Null(select.Known);
        Assert.Empty(AdminEntitySelect.FromSource<int>(null));
        Assert.Null(AdminEntitySelect.Find(null, 1));
    }

    private static EntityTestKit Kit(bool failing = false) => new(
        b => b.AddEntity<ShopDbContext, ShopItem>("item", e =>
        {
            e.DisplayName = "Items";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Column(p => p.Status);
            e.Field(p => p.Name);
            e.Field(p => p.Price);
            e.Field(p => p.Status).Option(ShopStatus.Active, "Live");
            e.Field(p => p.Secret).Options(failing ? (_, _) => throw new InvalidOperationException("source down") : SkusAsync).NoneOption("No SKU");
        }),
        configureServices: s => s.AddSingleton<SkuCatalog>());

    private static (AdminEntityService Service, AdminKit.Tests.Users.FakeAuthorization Authorization) Service(EntityTestKit kit)
    {
        Assert.Empty(kit.StartErrors());
        var unitOfWork = new FakeUnitOfWork();
        kit.Authorization.UnitOfWork = unitOfWork;
        var service = new AdminEntityService(
            kit.Authorization,
            unitOfWork,
            kit.Services.GetRequiredService<AdminEntityValues>(),
            new AdminContext(new AdminAuthenticationState()),
            kit.Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            new AdminEntityExportTickets(TimeProvider.System),
            NullLogger<AdminEntityService>.Instance);
        return (service, kit.Authorization);
    }
}
