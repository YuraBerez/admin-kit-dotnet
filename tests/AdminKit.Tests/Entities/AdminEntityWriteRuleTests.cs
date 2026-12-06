using System.Linq.Expressions;
using System.Text.Json;
using AdminKit.Entities;
using AdminKit.Security;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Entities;

/// <summary>
/// The write rules without a database (docs/plans/entity-crud.md, sections 6 and 8): start checks
/// E4, E6 and E9 (audit values), the EF model metadata of the fields, validation steps 1 to 4, the
/// setters, the audit shapes, and the service checks before any permission check or write.
/// </summary>
public sealed class AdminEntityWriteRuleTests
{
    private static AdminEntityMember Member<T>(Expression<Func<ShopItem, T>> getter) => new("m", "M", getter, AdminEntityExpressions.MemberPath(getter));

    [Fact]
    public async Task The_model_sets_required_length_precision_and_the_access_of_keys_and_tokens()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Id);
            e.Field(p => p.Name);
            e.Field(p => p.Price);
            e.Field(p => p.Version);
            e.Field(p => p.Secret);
            e.Field(p => p.Place.City);
            e.Field("pair", p => new AdminLatLng((double)p.Price, 0));
            e.Field("code", p => p.Name, (p, v) => p.Name = v);
        });

        Assert.Empty(kit.StartErrors());
        var item = kit.Catalog.Find("item")!;
        Assert.Equal(AdminEntityAccess.ReadOnly, item.Field("id")!.Access);
        Assert.Equal(AdminEntityAccess.ReadOnly, item.Field("version")!.Access);
        Assert.Equal(AdminEntityAccess.ReadOnly, item.Field("pair")!.Access);
        Assert.Equal(AdminEntityAccess.Writable, item.Field("code")!.Access);
        Assert.Equal(AdminEntityAccess.Writable, item.Field("place_city")!.Access);
        Assert.True(item.Field("name")!.ModelRequired);
        Assert.Equal(50, item.Field("name")!.MaxLength);
        Assert.False(item.Field("secret")!.IsRequired);
        Assert.Equal((6, 2), (item.Field("price")!.ModelPrecision, item.Field("price")!.ModelScale));
        Assert.Equal(["name", "price", "secret", "place_city", "code"], item.WritableFields(create: true).Select(f => f.Key));
    }

    [Fact]
    public async Task A_key_that_the_database_does_not_generate_is_written_on_create_only()
    {
        await using var kit = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopFixed>("fixed", e =>
        {
            e.DisplayName = "Fixed";
            e.Column(p => p.Code);
            e.Field(p => p.Code);
            e.Field(p => p.Name);
        }));

        Assert.Empty(kit.StartErrors());
        var code = kit.Catalog.Find("fixed")!.Field("code")!;
        Assert.Equal(AdminEntityAccess.CreateOnly, code.Access);
        Assert.True(code.CanWrite(create: true));
        Assert.False(code.CanWrite(create: false));
    }

    [Fact]
    public async Task E4_create_needs_a_parameterless_constructor_and_a_write_needs_a_writable_field()
    {
        await using var noConstructor = new EntityTestKit(b => b.AddEntity<ShopDbContext, ShopFixed>("fixed", e =>
        {
            e.DisplayName = "Fixed";
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create;
            e.Column(p => p.Code);
            e.Field(p => p.Name);
        }));
        await using var noField = EntityTestKit.Items(e =>
        {
            e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
            e.Column(p => p.Name);
            e.Field(p => p.Id);
        });

        Assert.Contains(noConstructor.StartErrors(), m => m.Contains("public parameterless constructor", StringComparison.Ordinal));
        var errors = noField.StartErrors();
        Assert.Contains(errors, m => m.Contains("Create needs at least one field", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("Update needs at least one field", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E6_the_soft_delete_member_type_and_the_filter_name_are_checked()
    {
        await using var valid = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.SoftDelete(p => p.DeletedAt, queryFilterName: "SoftDelete");
        });
        await using var invalid = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.SoftDelete(p => p.UpdatedAt, queryFilterName: "Missing");
        });
        await using var notMember = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.SoftDelete(p => p.Ignored.Length > 0);
        });

        await using var editable = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Field(p => p.DeletedAt);
            e.SoftDelete(p => p.DeletedAt);
        });

        Assert.Empty(valid.StartErrors());
        Assert.Equal("deleted_at", valid.Catalog.Find("item")!.SoftDelete!.Key);
        Assert.Contains(editable.StartErrors(), m => m.Contains("is also a field that the form can write", StringComparison.Ordinal));
        var errors = invalid.StartErrors();
        Assert.Contains(errors, m => m.Contains("Use DateTime?, DateTimeOffset? or bool", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("query filter 'Missing'", StringComparison.Ordinal));
        Assert.Contains(notMember.StartErrors(), m => m.Contains("SoftDelete(", StringComparison.Ordinal) && m.Contains("not a property access chain", StringComparison.Ordinal));
    }

    [Fact]
    public async Task E9_audit_values_on_a_sensitive_member_and_rules_on_the_wrong_kind_stop_the_start()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Field(p => p.Secret).Sensitive().AuditValues();
            e.Field(p => p.Price).MaxLength(5).Pattern("[0-9]+").Multiline();
            e.Field(p => p.Name).Range("a", "z").MaxLength(0).Pattern("(");
            e.Field(p => p.UpdatedAt).Range(DateTimeOffset.MaxValue, DateTimeOffset.MinValue);
        });

        var errors = kit.StartErrors();

        Assert.Contains(errors, m => m.Contains("'secret' is sensitive and cannot have AuditValues()", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("'price' has MaxLength() or Pattern()", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("'price' has Multiline()", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("'name' has Range()", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("MaxLength(0)", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("Pattern is not a valid regular expression", StringComparison.Ordinal));
        Assert.Contains(errors, m => m.Contains("'updated_at': Range needs two comparable values", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Steps_2_to_4_check_required_length_precision_annotations_range_and_pattern()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Field(p => p.Name).Pattern("[A-Z][a-z]+", "NameFormat");
            e.Field(p => p.Price).Range(1m, 100m);
            e.Field(p => p.Contact);
            e.Field(p => p.Secret).Required();
        });
        Assert.Empty(kit.StartErrors());
        var values = kit.Services.GetRequiredService<AdminEntityValues>();
        var item = kit.Catalog.Find("item")!;
        string? Check(string key, object? value) => values.Check(item, item.Field(key)!, value);

        Assert.Equal("Enter a value.", Check("name", null));
        Assert.Equal("Enter a value.", Check("secret", null));
        Assert.Null(Check("contact", null));
        Assert.Equal("Use at most 50 characters.", Check("name", new string('A', 51)));
        Assert.Equal("NameFormat", Check("name", "lamp"));
        Assert.Null(Check("name", "Lamp"));
        Assert.Equal("Use at most 6 digits, 2 of them after the decimal point.", Check("price", 12.345m));
        Assert.Equal("Use at most 6 digits, 2 of them after the decimal point.", Check("price", 12345.5m));
        Assert.Equal("Use a value from 1 to 100.", Check("price", 100.01m));
        Assert.Null(Check("price", 99.5m));
        Assert.NotNull(Check("contact", "not an address"));
        Assert.Null(Check("contact", "team@example.com"));
    }

    [Fact]
    public void Step_1_parses_the_text_of_each_kind_and_blank_text_is_null()
    {
        var json = Member(p => p.Attributes);
        json.Kind = AdminEntityKind.Json;
        var document = Member(p => p.Document);
        var pair = new AdminEntityMember("pair", "Pair", (Expression<Func<ShopItem, AdminLatLng?>>)(p => null), null);

        Assert.True(AdminEntityValues.TryParseInput(Member(p => p.Name), "  ", out var blank));
        Assert.Null(blank);
        Assert.True(AdminEntityValues.TryParseInput(Member(p => p.Name), " Lamp ", out var text));
        Assert.Equal(" Lamp ", text);
        Assert.True(AdminEntityValues.TryParseInput(Member(p => p.Price), "12.50", out var price));
        Assert.Equal(12.50m, price);
        Assert.False(AdminEntityValues.TryParseInput(Member(p => p.Price), "12,50", out _));
        Assert.True(AdminEntityValues.TryParseInput(Member(p => p.Status), "Active", out var status));
        Assert.Equal(ShopStatus.Active, status);
        Assert.False(AdminEntityValues.TryParseInput(Member(p => p.Status), "Gone", out _));
        Assert.True(AdminEntityValues.TryParseInput(json, "{\"a\": 1}", out var jsonText));
        Assert.Equal("{\"a\": 1}", jsonText);
        Assert.False(AdminEntityValues.TryParseInput(json, "{\"a\": ", out _));
        Assert.False(AdminEntityValues.TryParseInput(json, "\"" + new string('x', AdminEntityValues.MaxJsonBytes) + "\"", out _));
        Assert.True(AdminEntityValues.TryParseInput(document, "[1, 2]", out var parsed));
        Assert.Equal(JsonValueKind.Array, Assert.IsType<JsonDocument>(parsed).RootElement.ValueKind);
        Assert.True(AdminEntityValues.TryParseInput(pair, "48.1, -11.5", out var point));
        Assert.Equal(new AdminLatLng(48.1, -11.5), point);
        Assert.False(AdminEntityValues.TryParseInput(pair, "91, 0", out _));
        Assert.False(AdminEntityValues.TryParseInput(pair, "1", out _));
        Assert.Equal("48.1, -11.5", AdminEntityValues.ToText(pair, new AdminLatLng(48.1, -11.5)));
        Assert.Equal("Active", AdminEntityValues.ToText(Member(p => p.Status), ShopStatus.Active));
        Assert.Equal("true", AdminEntityValues.ToText(Member(p => p.Price), true));
        Assert.Equal(string.Empty, AdminEntityValues.ToText(Member(p => p.Secret), AdminEntityValues.Masked));
    }

    [Fact]
    public void The_writer_sets_a_member_chain_and_creates_a_missing_owned_object_and_the_reader_is_null_safe()
    {
        var city = Member(p => p.Place.City);
        var item = new ShopItem { Place = null! };

        Assert.Null(city.Read(item));
        city.Write(item, "Berlin");
        Member(p => p.Price).Write(item, 12m);
        Member(p => p.DeletedAt).Write(item, null);

        Assert.Equal("Berlin", item.Place.City);
        Assert.Equal("Berlin", city.Read(item));
        Assert.Equal(12m, item.Price);
        Assert.Throws<InvalidOperationException>(() => new AdminEntityMember("pair", "Pair", (Expression<Func<ShopItem, int>>)(p => p.Id + 1), null).Write(item, 1));
    }

    [Fact]
    public void The_audit_shape_has_the_changed_keys_and_values_only_for_audit_values_fields()
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.Column(p => p.Name);
        options.Field(p => p.Name);
        options.Field(p => p.Status).AuditValues();
        options.Field(p => p.Attributes).Json().AuditValues();
        options.Field(p => p.Secret).Sensitive();
        var catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopItem>("item", options)], []);
        var entity = catalog.Find("item")!;
        entity.Field("attributes")!.Kind = AdminEntityKind.Json;
        var row = new ShopItem { Name = "Lamp", Status = ShopStatus.Active, Attributes = "{\"a\":1}", Secret = "x" };

        var shape = AdminEntityAudit.Shape(entity, ["secret", "attributes", "status", "name"], m => m.Read(row));
        var namesOnly = AdminEntityAudit.Shape(entity, ["name", "secret"], m => m.Read(row));

        Assert.Equal(
            """{"changed":["name","status","attributes","secret"],"values":{"status":"Active","attributes":{"a":1}}}""",
            JsonSerializer.Serialize(shape));
        Assert.Equal("""{"changed":["name","secret"]}""", JsonSerializer.Serialize(namesOnly));
        Assert.Equal("""{"title":"Lamp"}""", JsonSerializer.Serialize(AdminEntityAudit.Deleted("Lamp")));
        Assert.Equal("entities.item", AdminEntityAudit.TargetType(entity));
    }

    [Fact]
    public void The_audit_result_maps_each_status_and_a_new_row_gives_the_target_id()
    {
        var options = new AdminEntityOptions<ShopItem> { DisplayName = "Items" };
        options.Column(p => p.Name);
        options.Field(p => p.Name);
        options.Field(p => p.Price);
        var entity = new AdminEntity<ShopDbContext, ShopItem>("item", options);

        var created = AdminEntityAudit.Result(entity, AdminEntityWriteResult.Success("42", "after"));
        var invalid = AdminEntityAudit.Result(entity, AdminEntityWriteResult.Invalid(new Dictionary<string, string> { ["price"] = "secret words", ["name"] = "x", [""] = "row" }));

        Assert.Equal((AdminAuditOutcome.Succeeded, "42"), (created.Outcome, created.TargetId));
        Assert.Equal("invalid (name, price)", invalid.Reason);
        Assert.Equal("not_found", AdminEntityAudit.Result(entity, AdminEntityWriteResult.NotFound()).Reason);
        Assert.Equal("conflict", AdminEntityAudit.Result(entity, AdminEntityWriteResult.Conflict()).Reason);
        Assert.Equal("in_use", AdminEntityAudit.Result(entity, AdminEntityWriteResult.InUse()).Reason);
        Assert.Equal("duplicate", AdminEntityAudit.Result(entity, AdminEntityWriteResult.Duplicate()).Reason);
        Assert.Equal(AdminAuditOutcome.Failed, AdminEntityAudit.Result(entity, AdminEntityWriteResult.NotFound()).Outcome);
        Assert.Throws<ArgumentException>(() => AdminAuditResult.Created(" "));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_soft_delete_sets_true_or_the_utc_time_of_now(bool local)
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var at = Member(p => p.DeletedAt);
        at.LocalTimestamp = local;

        var value = (DateTime)AdminEntity<ShopDbContext, ShopItem>.DeletedValue(at, time);

        Assert.Equal(new DateTime(2026, 12, 6, 10, 0, 0), value);
        Assert.Equal(local ? DateTimeKind.Unspecified : DateTimeKind.Utc, value.Kind);
        Assert.Equal(true, AdminEntity<ShopDbContext, ShopItem>.DeletedValue(new AdminEntityMember("d", "D", (Expression<Func<ShopItem, bool>>)(p => p.Id > 0), null), time));
        Assert.Equal(time.GetUtcNow(), AdminEntity<ShopDbContext, ShopItem>.DeletedValue(Member(p => (DateTimeOffset?)p.UpdatedAt), time));
    }

    [Fact]
    public async Task The_service_rejects_a_field_outside_the_allowlist_a_wrong_type_and_a_missing_reason_before_any_check()
    {
        await using var kit = Writable();
        var (service, authorization, _) = Service(kit);
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["secret_note"] = "x" }, null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["id"] = 8 }, null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["price"] = "12" }, null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?>(), null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, string.Empty, new Dictionary<string, object?> { ["name"] = "Lamp" }, null, null));
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["name"] = "Lamp" }, null, new string('r', 1001)));
        await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteAsync(item, "7", " "));
        Assert.Empty(authorization.Checks);
    }

    [Fact]
    public async Task A_field_rule_failure_returns_invalid_with_no_permission_check_and_no_write()
    {
        await using var kit = Writable();
        var (service, authorization, _) = Service(kit);
        var item = kit.Catalog.Find("item")!;

        var update = await service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["name"] = new string('a', 51) }, null, null);
        var create = await service.CreateAsync(item, new Dictionary<string, object?> { ["price"] = 1m }, null);

        Assert.Equal(AdminEntityWriteStatus.Invalid, update.Status);
        Assert.Equal(["name"], update.Errors.Keys);
        Assert.Equal(AdminEntityWriteStatus.Invalid, create.Status);
        Assert.Equal("Enter a value.", create.Errors["name"]);
        Assert.Empty(authorization.Checks);
    }

    [Fact]
    public async Task A_write_checks_read_and_its_permission_in_a_unit_of_work_and_a_denial_writes_nothing()
    {
        await using var kit = Writable();
        var (service, authorization, unitOfWork) = Service(kit);
        authorization.UnitOfWork = unitOfWork;
        authorization.Allowed.Add("entities.item.read");
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["name"] = "Lamp" }, null, null));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.CreateAsync(item, new Dictionary<string, object?> { ["name"] = "Lamp", ["price"] = 1m }, null));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => service.DeleteAsync(item, "7", "duplicate"));

        Assert.Equal(
            ["entities.item.read", "entities.item.update", "entities.item.read", "entities.item.create", "entities.item.read", "entities.item.delete"],
            authorization.CheckedInUnit);
    }

    [Fact]
    public async Task An_operation_that_the_entity_does_not_enable_is_refused()
    {
        await using var kit = EntityTestKit.Items(e =>
        {
            e.Column(p => p.Name);
            e.Field(p => p.Name);
        });
        var (service, authorization, _) = Service(kit);
        var item = kit.Catalog.Find("item")!;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(item, new Dictionary<string, object?> { ["name"] = "Lamp" }, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(item, "7", new Dictionary<string, object?> { ["name"] = "Lamp" }, null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(item, "7", "reason"));
        Assert.Empty(authorization.Checks);
    }

    private static EntityTestKit Writable() => EntityTestKit.Items(e =>
    {
        e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update | AdminEntityOperations.Delete;
        e.Column(p => p.Name);
        e.Field(p => p.Id);
        e.Field(p => p.Name);
        e.Field(p => p.Price);
    });

    private static (AdminEntityService Service, AdminKit.Tests.Users.FakeAuthorization Authorization, FakeUnitOfWork UnitOfWork) Service(EntityTestKit kit)
    {
        Assert.Empty(kit.StartErrors());
        var unitOfWork = new FakeUnitOfWork();
        var service = new AdminEntityService(
            kit.Authorization,
            unitOfWork,
            kit.Services.GetRequiredService<AdminEntityValues>(),
            new AdminContext(new AdminAuthenticationState()),
            kit.Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            new AdminEntityExportTickets(TimeProvider.System),
            NullLogger<AdminEntityService>.Instance);
        return (service, kit.Authorization, unitOfWork);
    }
}
