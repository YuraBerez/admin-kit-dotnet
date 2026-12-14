using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using AdminKit.Tests.Shell;
using AdminKit.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Users;

public sealed class UserDetailTests : UserShellContext
{
    private readonly Guid _admin = Guid.NewGuid();
    private bool _popovers;
    private IRenderedComponent<MudDialogProvider>? _dialogs;

    private static readonly AdminUserDetails Ada = new()
    {
        Id = "c/1+x",
        DisplayName = "Ada Customer",
        Email = "ada@example.com",
        EmailConfirmed = true,
        PendingEmail = "ada.new@example.com",
        CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero),
        LastSignInAt = new DateTimeOffset(2026, 2, 3, 4, 5, 0, TimeSpan.Zero),
        Version = "v1",
        Values = new Dictionary<string, object?> { ["plan"] = "pro", ["verified"] = true, ["website"] = "javascript:alert(1)", ["note"] = "old note", ["score"] = 12L, ["renews_at"] = new DateTimeOffset(2026, 5, 6, 9, 8, 0, TimeSpan.FromHours(2)) },
    };

    public UserDetailTests()
    {
        Services.AddSingleton(SlotKit.Catalog(b => b.AddUserTab<OrdersTab>("Orders", EvaluatorKit.Read)));
        Services.AddSingleton(new SlotInstances());
        UserService.Find = (type, id) => type.Key == "customer" && id == Ada.Id ? Ada : null;
        SignIn(mfa: true, "users.customer.read", EvaluatorKit.Read);
    }

    [Fact]
    public void Shows_the_header_every_field_value_per_kind_and_the_tabs_with_the_user()
    {
        var page = Render("customer", Ada.Id);

        Assert.Equal(("customer", "c/1+x"), Assert.Single(UserService.Finds));
        Assert.Equal("Ada Customer", page.Find("h1").TextContent.Trim());
        Assert.Equal("ada@example.com", page.Find(".adminkit-user-email").TextContent.Trim());
        Assert.Equal("Pending: ada.new@example.com", page.Find(".adminkit-user-pending").TextContent.Trim());
        Assert.Equal("Yes", page.Find(".adminkit-user-confirmed").TextContent.Trim());
        Assert.NotNull(page.Find(".adminkit-user-active"));
        Assert.Contains("2026-02-03 04:05", page.Find(".adminkit-user-header").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("UTC", page.Find(".adminkit-user-header").TextContent, StringComparison.Ordinal);
        Assert.Equal("UTC+00:00", page.Find(".adminkit-user-header span[title]").GetAttribute("title"));
        Assert.Equal("c/1+x", page.Find(".adminkit-user-header .adminkit-id-text").GetAttribute("title"));
        Assert.All(page.FindAll(".adminkit-user-header th, .adminkit-user-profile th"), th => Assert.Equal("row", th.GetAttribute("scope")));
        Assert.NotNull(page.Find(".adminkit-user-confirmed .adminkit-status-success svg"));
        Assert.Equal(
            ["Plan:Pro", "Verified:Yes", "Website:javascript:alert(1)", "Note:old note", "Score:12", "Renews:2026-05-06 07:08"],
            page.FindAll(".adminkit-user-profile tr").Select(tr => tr.QuerySelector("th")!.TextContent.Trim() + ":" + tr.QuerySelector("td")!.TextContent.Trim()));
        Assert.Empty(page.FindAll(".adminkit-user-profile a"));
        Assert.Equal("OrdersTab customer/c/1+x", page.Find("p.slot").TextContent);
        Assert.Equal("users/customer", page.Find("a[data-user-button=back]").GetAttribute("href"));
    }

    [Fact]
    public void A_user_that_the_store_of_the_type_does_not_find_shows_not_found_and_no_tab_or_control()
    {
        SignIn(mfa: true, "users.customer.read", "users.customer.edit", "users.customer.change_email", EvaluatorKit.Read);

        var page = Render("customer", "p-1");

        Assert.NotNull(page.Find(".adminkit-user-not-found"));
        Assert.Equal("users/customer", page.Find(".adminkit-user-not-found a").GetAttribute("href"));
        Assert.Empty(page.FindAll("p.slot"));
        Assert.Empty(page.FindAll(".adminkit-user-header"));
        Assert.Empty(page.FindAll("[data-user-button=edit]"));
        Assert.Empty(page.FindAll("[data-user-button=change-email]"));
    }

    [Fact]
    public void A_missing_id_is_not_found()
    {
        Assert.NotNull(Render("customer", null).Find(".adminkit-user-not-found"));
        Assert.Equal([("customer", string.Empty)], UserService.Finds);
    }

    [Fact]
    public void An_unknown_type_renders_nothing_and_reads_no_user()
    {
        Assert.Empty(Render("Customer", Ada.Id).FindAll("h1"));
        Assert.Empty(UserService.Finds);
    }

    [Fact]
    public void A_store_error_shows_a_general_text_and_retry_loads_again()
    {
        UserService.FindThrows = new AdminUserStoreException("customer", "find", timedOut: true);
        var page = Render("customer", Ada.Id);

        Assert.Contains("did not answer in time", page.Find(".adminkit-user-error").TextContent, StringComparison.Ordinal);
        UserService.FindThrows = null;
        page.Find(".adminkit-user-error button").Click();

        page.WaitForAssertion(() => Assert.Equal("Ada Customer", page.Find("h1").TextContent.Trim()));
        Assert.Equal(2, UserService.Finds.Count);
    }

    [Fact]
    public void A_reader_gets_no_edit_and_no_change_email_button()
    {
        var reader = Render("customer", Ada.Id);

        Assert.Empty(reader.FindAll("[data-user-button=edit]"));
        Assert.Empty(reader.FindAll("[data-user-button=change-email]"));
    }

    [Fact]
    public void The_edit_and_change_email_permissions_show_their_buttons()
    {
        SignIn(mfa: true, "users.customer.read", "users.customer.edit", "users.customer.change_email");

        var editor = Render("customer", Ada.Id);

        Assert.NotNull(editor.Find("[data-user-button=edit]"));
        Assert.NotNull(editor.Find("[data-user-button=change-email]"));
    }

    [Fact]
    public void A_type_without_the_capabilities_shows_no_write_control_even_for_a_SuperAdmin()
    {
        Grants.BuiltIn(_admin, AdminKit.Authorization.AdminBuiltInRoleIds.SuperAdmin);
        UserService.Find = (_, id) => new AdminUserDetails { Id = id, DisplayName = "Pat Partner" };

        var page = Render("partner", "p-1");

        Assert.Equal("Pat Partner", page.Find("h1").TextContent.Trim());
        Assert.NotNull(page.Find(".adminkit-user-no-fields"));
        Assert.Empty(page.FindAll("[data-user-button=edit]"));
        Assert.Empty(page.FindAll("[data-user-button=change-email]"));
    }

    [Fact]
    public async Task The_edit_form_sends_only_the_changed_fields_with_their_kinds_and_the_reason()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=edit]").Click();

        Assert.Equal(["plan", "website", "note", "score", "renews_at"], page.FindAll(".adminkit-user-input").Select(e => Classes(e.ClassName!)));
        Assert.Contains("Renews (UTC+00:00)", page.Find(".adminkit-user-input-renews_at").TextContent, StringComparison.Ordinal);
        Assert.Equal("2026-05-06T07:08", page.Find(".adminkit-user-input-renews_at input").GetAttribute("value"));
        Assert.True(page.Find(".adminkit-user-edit-form .adminkit-button-primary").HasAttribute("disabled"));
        Assert.Equal("No changes yet.", page.Find(".adminkit-form-actions-reason").TextContent.Trim());

        page.Find(".adminkit-user-input-score input").Input(" 42 ");
        await page.InvokeAsync(() => Select(page, "plan").ValueChanged.InvokeAsync("free"));
        page.Find(".adminkit-user-edit-reason input").Input("ticket 9");
        Save(page);

        var (user, changes, reason) = Assert.Single(UserService.ProfileChanges);
        Assert.Same(Ada, user);
        Assert.Equal(new Dictionary<string, object?> { ["plan"] = "free", ["score"] = 42L }, changes);
        Assert.Equal("ticket 9", reason);
        page.WaitForAssertion(() => Assert.Contains(Services.GetRequiredService<ISnackbar>().ShownSnackbars, x => x.Message == "The profile is saved."));
        Assert.Empty(page.FindAll(".adminkit-user-message"));
        Assert.Empty(page.FindAll(".adminkit-user-edit-form"));
        Assert.Equal(2, UserService.Finds.Count);
    }

    [Fact]
    public async Task The_form_checks_each_field_like_the_service_and_sends_nothing_on_an_error()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=edit]").Click();

        page.Find(".adminkit-user-input-score input").Input("101");
        page.Find(".adminkit-user-input-note input").Input("Has Capitals");
        page.Find(".adminkit-user-input-website input").Input("javascript:alert(2)");
        await page.InvokeAsync(() => Select(page, "plan").ValueChanged.InvokeAsync(string.Empty));
        Save(page);

        Assert.Empty(UserService.ProfileChanges);
        var errors = page.FindAll(".mud-input-helper-text").Select(e => e.TextContent.Trim()).Where(t => t.Length > 0).ToList();
        Assert.Contains("The value is out of the allowed range.", errors);
        Assert.Contains("The value does not have the expected format.", errors);
        Assert.Contains("Enter an absolute http, https or mailto address.", errors);
        Assert.Contains("Enter a value.", errors);

        page.Find(".adminkit-user-input-score input").Input("1.5");
        page.Find(".adminkit-user-input-note input").Input(new string('a', 21));
        Save(page);
        errors = page.FindAll(".mud-input-helper-text").Select(e => e.TextContent.Trim()).ToList();
        Assert.Contains("The value is not valid.", errors);
        Assert.Contains("Use at most 20 characters.", errors);
        Assert.Empty(UserService.ProfileChanges);
    }

    [Fact]
    public void Store_field_errors_show_on_their_fields_and_the_store_message_in_the_alert()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        UserService.WriteResult = AdminUserResult.Invalid(new Dictionary<string, string> { ["note"] = "Taken by another user", ["other"] = "Not shown" }, "Fix the note");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=edit]").Click();

        page.Find(".adminkit-user-input-note input").Input("new note");
        Save(page);

        page.WaitForAssertion(() => Assert.Equal("Fix the note", page.Find(".adminkit-user-message").TextContent.Trim()));
        Assert.Contains("Taken by another user", page.Find(".adminkit-user-input-note").ParentElement!.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Not shown", page.Markup, StringComparison.Ordinal);
        Assert.NotNull(page.Find(".adminkit-user-edit-form"));
    }

    [Theory]
    [InlineData("conflict", "The change conflicts with the current data. Reload the user and try again.", true)]
    [InlineData("not_found", "The user no longer exists.", true)]
    [InlineData("timeout", "The user store did not answer in time. The change may have happened; reload the user to check.", true)]
    [InlineData("failed", "The change failed. The error is in the server log.", false)]
    [InlineData("rejected", "The account is on hold.", false)]
    public void A_failed_write_shows_its_text_and_offers_a_reload_when_the_data_can_be_stale(string kind, string text, bool reload)
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        switch (kind)
        {
            case "conflict":
                UserService.WriteResult = AdminUserResult.Conflict();
                break;
            case "not_found":
                UserService.WriteResult = AdminUserResult.NotFound();
                break;
            case "rejected":
                UserService.WriteResult = AdminUserResult.Rejected("The account is on hold.");
                break;
            default:
                UserService.WriteThrows = new AdminUserStoreException("customer", "edit", timedOut: kind == "timeout");
                break;
        }

        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=edit]").Click();
        page.Find(".adminkit-user-input-score input").Input("5");
        Save(page);

        page.WaitForAssertion(() => Assert.StartsWith(text, page.Find(".adminkit-user-message").TextContent.Trim(), StringComparison.Ordinal));
        Assert.Equal(reload, page.FindAll("[data-user-button=reload]").Count == 1);
    }

    [Fact]
    public void The_change_email_form_checks_the_email_and_requires_a_reason()
    {
        SignIn(mfa: true, "users.customer.read", "users.customer.change_email");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=change-email]").Click();

        Assert.Contains("The email changes after the user confirms it.", page.Find(".adminkit-form-section-help").TextContent, StringComparison.Ordinal);
        Assert.Equal("The current address is not told about this change.", page.Find(".adminkit-user-email-old").TextContent.Trim());

        page.Find(".adminkit-user-new-email input").Input("ADA@example.com");
        EmailRun(page);
        Assert.Contains("The new email is the current email.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Enter a reason.", page.Markup, StringComparison.Ordinal);

        page.Find(".adminkit-user-new-email input").Input("not an email");
        page.Find(".adminkit-user-email-reason input").Input("ticket 3");
        EmailRun(page);
        Assert.Contains("Enter a valid email address.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(UserService.EmailChanges);

        page.Find(".adminkit-user-new-email input").Input("  ada.2@example.com ");
        EmailRun(page);

        Assert.Equal(("ada.2@example.com", "ticket 3"), (UserService.EmailChanges.Single().NewEmail, UserService.EmailChanges.Single().Reason));
        page.WaitForAssertion(() => Assert.Contains(Services.GetRequiredService<ISnackbar>().ShownSnackbars, x => x.Message == "The confirmation message is sent. The email changes after the user confirms it."));
        Assert.Empty(page.FindAll(".adminkit-user-email-form"));
    }

    [Fact]
    public async Task The_save_asks_first_with_the_changed_fields_and_a_cancel_sends_nothing()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=edit]").Click();
        page.Find(".adminkit-user-input-score input").Input("42");
        await page.InvokeAsync(() => Select(page, "plan").ValueChanged.InvokeAsync("free"));

        page.Find(".adminkit-user-edit-form .adminkit-button-primary").Click();

        Assert.Equal("These fields change: Plan, Score.", _dialogs!.Find(".adminkit-confirm-message").TextContent.Trim());
        _dialogs!.Find(".adminkit-button-quiet").Click();
        Assert.Empty(UserService.ProfileChanges);
        Assert.NotNull(page.Find(".adminkit-user-edit-form"));
    }

    [Fact]
    public void The_email_change_asks_first_with_the_old_and_the_new_address_and_a_cancel_sends_nothing()
    {
        SignIn(mfa: true, "users.customer.read", "users.customer.change_email");
        var page = Render("customer", Ada.Id);
        page.Find("[data-user-button=change-email]").Click();
        page.Find(".adminkit-user-new-email input").Input("ada.2@example.com");
        page.Find(".adminkit-user-email-reason input").Input("ticket 3");

        page.Find(".adminkit-user-email-form .adminkit-button-primary").Click();

        var text = _dialogs!.Find(".adminkit-confirm-message").TextContent;
        Assert.Contains("ada@example.com", text, StringComparison.Ordinal);
        Assert.Contains("ada.2@example.com", text, StringComparison.Ordinal);
        _dialogs!.Find(".adminkit-button-quiet").Click();
        Assert.Empty(UserService.EmailChanges);
    }

    [Fact]
    public void Leaving_with_unsaved_changes_asks_first_and_a_cancel_stays_on_the_page()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.edit");
        var page = Render("customer", Ada.Id);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var here = navigation.Uri;
        page.Find("[data-user-button=edit]").Click();

        page.Find(".adminkit-user-input-score input").Input("42");
        navigation.NavigateTo("users/customer");

        Assert.Equal("The changes of the profile are not saved. If you leave, they are lost.", _dialogs!.Find(".adminkit-confirm-message").TextContent.Trim());
        _dialogs!.Find(".adminkit-button-quiet").Click();
        Assert.Equal(here, navigation.Uri);
    }

    [Fact]
    public void Leaving_with_a_typed_new_email_asks_first()
    {
        SignIn(mfa: true, "users.customer.read", "users.customer.change_email");
        var page = Render("customer", Ada.Id);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var here = navigation.Uri;
        page.Find("[data-user-button=change-email]").Click();

        // An open form with no text does not ask; a typed address does.
        navigation.NavigateTo("users/customer");
        Assert.Empty(_dialogs!.FindAll(".adminkit-confirm-message"));
        navigation.NavigateTo(here);
        page = Render("customer", Ada.Id);
        page.Find("[data-user-button=change-email]").Click();
        page.Find(".adminkit-user-new-email input").Input("ada.2@example.com");
        navigation.NavigateTo("users/customer");

        Assert.Equal("The changes of the profile are not saved. If you leave, they are lost.", _dialogs!.Find(".adminkit-confirm-message").TextContent.Trim());
    }

    [Fact]
    public void A_user_who_never_signed_in_shows_never()
    {
        UserService.Find = (_, _) => new AdminUserDetails { Id = "c-9", DisplayName = "New", Email = "new@example.com" };

        var page = Render("customer", "c-9");

        Assert.Equal("Never", page.FindAll(".adminkit-user-header tr").Single(tr => tr.QuerySelector("th")!.TextContent.Trim() == "Last sign-in").QuerySelector("td")!.TextContent.Trim());
    }

    [Fact]
    public void Without_an_mfa_session_the_change_email_button_shows_and_the_denial_goes_to_the_layout_for_step_up()
    {
        SignIn(mfa: false, "users.customer.read", "users.customer.change_email");
        UserService.WriteThrows = new AdminForbiddenException("users.customer.change_email", AdminForbiddenReason.MfaRequired);
        var page = Render("customer", Ada.Id);

        page.Find("[data-user-button=change-email]").Click();
        page.Find(".adminkit-user-new-email input").Input("ada.2@example.com");
        page.Find(".adminkit-user-email-reason input").Input("ticket 3");

        // Not caught by the page: the layout's error boundary sends the browser to the step-up page.
        var ex = Assert.Throws<AdminForbiddenException>(() => EmailRun(page));
        Assert.Equal(AdminForbiddenReason.MfaRequired, ex.Reason);
    }

    private void SignIn(bool mfa, params string[] permissions)
    {
        AdminState.Set(Principals.Admin(_admin, mfa));
        Grants.Clear(_admin);
        Grants.Custom(_admin, permissions);
    }

    private IRenderedComponent<UserDetail> Render(string type, string? id)
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(id is null ? $"users/{type}/details" : $"users/{type}/details?id={Uri.EscapeDataString(id)}");
        if (!_popovers)
        {
            Render<MudPopoverProvider>();
            _dialogs = Render<MudDialogProvider>();
            _popovers = true;
        }

        return Render<UserDetail>(p => p.Add(c => c.Type, type));
    }

    // The save and the email change ask first: the click opens the confirm dialog and this confirms it.
    private void Save(IRenderedComponent<UserDetail> page)
    {
        page.Find(".adminkit-user-edit-form .adminkit-button-primary").Click();
        ConfirmIfAsked();
    }

    private void EmailRun(IRenderedComponent<UserDetail> page)
    {
        page.Find(".adminkit-user-email-form .adminkit-button-primary").Click();
        ConfirmIfAsked();
    }

    private void ConfirmIfAsked()
    {
        if (_dialogs!.FindAll(".adminkit-confirm-message").Count > 0)
        {
            _dialogs!.Find(".adminkit-button-primary").Click();
        }
    }

    private static MudSelect<string> Select(IRenderedComponent<UserDetail> page, string field) =>
        page.FindComponents<MudSelect<string>>().First(s => s.Instance.Class!.Contains("adminkit-user-input-" + field, StringComparison.Ordinal)).Instance;

    private static string Classes(string className) =>
        className.Split(' ').First(c => c.StartsWith("adminkit-user-input-", StringComparison.Ordinal))["adminkit-user-input-".Length..];
}
