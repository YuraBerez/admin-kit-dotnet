using AdminKit.Components;
using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Entities;

public sealed class EditorRow
{
    public Guid Id { get; set; }

    public int TagId { get; set; }

    public DateTime Starts { get; set; }

    public DateOnly Day { get; set; }

    public TimeOnly At { get; set; }
}

/// <summary>The entity form editors: ID, date, date and time in the admin time zone, time, and a reference whose target the admin may not read.</summary>
public sealed class EntityFormEditorTests : ShellTestContext
{
    private static readonly Guid Key = Guid.Parse("1a2b3c4d-1111-2222-3333-444444444444");

    public EntityFormEditorTests()
    {
        var tag = new AdminEntityOptions<ShopTag> { DisplayName = "Tags" };
        tag.Title(t => t.Text);
        tag.Column(t => t.Text);
        var row = new AdminEntityOptions<EditorRow> { DisplayName = "Rows" };
        row.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
        row.Column(r => r.TagId);
        row.Field(r => r.Id);
        row.Field(r => r.TagId).Reference<ShopTag>(t => t.Text);
        row.Field(r => r.Starts);
        row.Field(r => r.Day);
        row.Field(r => r.At);
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopTag>("tag", tag), new AdminEntity<ShopDbContext, EditorRow>("row", row)], []);
        Assert.Empty(Catalog.Errors);

        // The model check sets this for a key; there is no model here.
        Catalog.Find("row")!.Field("id")!.Access = AdminEntityAccess.CreateOnly;
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
        Services.AddScoped<IAdminAuthorization>(_ => Access);
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    internal FakeAuthorization Access { get; } = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private static AdminEntityRecord Row() =>
        new(Key.ToString(), null, [Key, new AdminEntityDisplay(4, "Red"), new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc), new DateOnly(2026, 6, 2), new TimeOnly(9, 30)], [], null);

    private IRenderedComponent<EntityEdit> Edit()
    {
        Service.Record = _ => Row();
        Navigation.NavigateTo($"entities/row/edit?id={Key}");
        return Render<EntityEdit>(p => p.Add(c => c.Entity, "row"));
    }

    private static IRenderedComponent<AdminDateField> DayField(IRenderedComponent<EntityEdit> page) =>
        page.FindComponents<AdminDateField>().First(f => f.Instance.Label == "Day");

    private void Zone(string id) =>
        Services.AddSingleton(Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin", Dashboard = { TimeZone = id } }));

    [Fact]
    public void A_key_that_the_edit_form_cannot_change_shows_the_short_id_with_the_copy_button()
    {
        Access.Allowed.Add("entities.tag.read");

        var page = Edit();

        Assert.Equal("1a2b3c4d", page.Find(".adminkit-entity-id .adminkit-id-text").TextContent);
        Assert.Equal(Key.ToString(), page.Find(".adminkit-entity-id .adminkit-id-text").GetAttribute("title"));
        Assert.NotNull(page.Find(".adminkit-entity-id button.adminkit-id-copy"));
    }

    [Fact]
    public async Task A_new_row_has_a_key_input_with_the_format_hint_and_a_bad_key_is_not_sent()
    {
        Access.Allowed.Add("entities.tag.read");
        Navigation.NavigateTo("entities/row/new");
        var page = Render<EntityNew>(p => p.Add(c => c.Entity, "row"));

        Assert.Contains("A GUID, for example", page.Find(".adminkit-entity-input-id").TextContent, StringComparison.Ordinal);
        await page.Find(".adminkit-entity-input-id input").InputAsync(new() { Value = "not-a-guid" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.Empty(Service.Writes);
        Assert.Contains("Not a valid value.", page.Find(".adminkit-entity-input-id").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_date_has_a_calendar_and_the_time_is_a_time_input_and_both_send_their_values()
    {
        Access.Allowed.Add("entities.tag.read");
        var page = Edit();

        Assert.Equal(new DateOnly(2026, 6, 2), DayField(page).Instance.Value);
        Assert.Equal("time", page.Find(".adminkit-entity-input-at input").GetAttribute("type"));
        Assert.Equal("09:30", page.Find(".adminkit-entity-input-at input").GetAttribute("value"));

        await page.InvokeAsync(() => DayField(page).Instance.ValueChanged.InvokeAsync(new DateOnly(2026, 7, 4)));
        await page.Find(".adminkit-entity-input-at input").InputAsync(new() { Value = "18:05" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal(new DateOnly(2026, 7, 4), write.Values["day"]);
        Assert.Equal(new TimeOnly(18, 5), write.Values["at"]);
        Assert.Equal(2, write.Values.Count);
    }

    [Fact]
    public async Task A_date_and_time_shows_in_the_admin_time_zone_and_is_sent_as_utc()
    {
        Zone("Europe/Kyiv");
        Access.Allowed.Add("entities.tag.read");
        var page = Edit();

        // 10:00 UTC on 1 June is 13:00 in Kyiv (UTC+3).
        Assert.Matches("Starts \\(UTC\\+0[23]:00\\)", page.Find(".adminkit-entity-datetime").TextContent);
        Assert.Equal("13:00", page.Find(".adminkit-entity-time input").GetAttribute("value"));
        var dateField = page.FindComponents<AdminDateField>().First(f => f.Instance.Label.StartsWith("Starts", StringComparison.Ordinal));
        Assert.Equal(new DateOnly(2026, 6, 1), dateField.Instance.Value);

        await page.Find(".adminkit-entity-time input").InputAsync(new() { Value = "14:30" });
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        var write = Assert.Single(Service.Writes);
        Assert.Equal(new DateTime(2026, 6, 1, 11, 30, 0, DateTimeKind.Utc), write.Values["starts"]);
        Assert.Single(write.Values);
    }

    [Fact]
    public async Task The_zone_label_uses_the_offset_of_the_date_in_the_field_not_of_today()
    {
        Zone("Europe/Kyiv");
        Access.Allowed.Add("entities.tag.read");
        var page = Edit();
        Assert.Contains("Starts (UTC+03:00)", page.Find(".adminkit-entity-datetime").TextContent, StringComparison.Ordinal);

        var dateField = page.FindComponents<AdminDateField>().First(f => f.Instance.Label.StartsWith("Starts", StringComparison.Ordinal));
        await page.InvokeAsync(() => dateField.Instance.ValueChanged.InvokeAsync(new DateOnly(2026, 1, 15)));

        Assert.Contains("Starts (UTC+02:00)", page.Find(".adminkit-entity-datetime").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_date_and_time_in_UTC_keeps_the_UTC_label_and_a_time_that_a_clock_change_skips_is_not_sent()
    {
        Access.Allowed.Add("entities.tag.read");
        var page = Edit();
        Assert.Contains("Starts (UTC)", page.Find(".adminkit-entity-datetime").TextContent, StringComparison.Ordinal);

        Assert.Equal("2026-06-01 12:00", AdminEntityValues.ToZoneInput(Catalog.Find("row")!.Field("starts")!, "2026-06-01 09:00", TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")));
        var starts = Catalog.Find("row")!.Field("starts")!;
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

        // 03:30 on 29 March 2026 does not exist in Kyiv (the clock goes from 03:00 to 04:00).
        Assert.Null(AdminEntityValues.FromZoneInput(starts, "2026-03-29 03:30", kyiv));
        Assert.Equal("2026-06-01 11:30", AdminEntityValues.FromZoneInput(starts, "2026-06-01 14:30", kyiv));
        Assert.Equal("2026-05-31 21:00", AdminEntityValues.FromZoneInput(starts, "2026-06-01", kyiv));
        Assert.Equal("garbage", AdminEntityValues.FromZoneInput(starts, "garbage", kyiv));
        await Task.CompletedTask;
    }

    [Fact]
    public void A_reference_the_admin_can_read_has_a_picker_and_one_the_admin_cannot_read_shows_the_short_key_only()
    {
        Access.Allowed.Add("entities.tag.read");
        var readable = Edit();
        Assert.Equal("Red", readable.Find("input.adminkit-picker-input").GetAttribute("value"));

        Access.Allowed.Clear();
        var hidden = Edit();

        Assert.Empty(hidden.FindAll("input.adminkit-picker-input"));
        Assert.Equal("4", hidden.Find(".adminkit-entity-reference input").GetAttribute("value"));
        Assert.True(hidden.Find(".adminkit-entity-reference input").HasAttribute("readonly"));
        Assert.Contains("cannot read the target", hidden.Find(".adminkit-entity-reference").TextContent, StringComparison.Ordinal);
    }
}
