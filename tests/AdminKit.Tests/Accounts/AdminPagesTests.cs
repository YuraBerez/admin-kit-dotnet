using AdminKit.Accounts;
using AdminKit.Roles;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Accounts;

public sealed class AdminPagesTests : ShellTestContext
{
    private static readonly Guid Reader = Guid.NewGuid();
    private static readonly Guid Locked = Guid.NewGuid();
    private readonly FakeManagementService _admins = new();
    private readonly RecordingAssignmentService _assignments = new();
    private readonly Guid _id = Guid.NewGuid();

    public AdminPagesTests()
    {
        Services.AddSingleton<IAdminManagementService>(_admins);
        Services.AddSingleton<IAdminRoleAssignmentService>(_assignments);
        _assignments.Roles.AddRange([new AdminAssignableRole(Reader, "Reader", "custom", null, true), new AdminAssignableRole(Locked, "SuperAdmin", "built-in", null, false)]);
    }

    [Fact]
    public void The_list_shows_each_admin_with_status_and_roles_and_the_open_invitations()
    {
        _admins.Admins.Add(new AdminSummary(_id, "ann@example.com", "Ann", ["Reader", "Support"], true, AdminAccountStatus.Locked, null));
        _admins.Invitations.Add(new AdminInvitationSummary(Guid.NewGuid(), "bob@example.com", ["Reader"], Time.GetUtcNow(), Time.GetUtcNow().AddHours(-1), Expired: true));

        var page = Render<AdminList>();

        var tables = page.FindAll("table");
        var row = tables[0].QuerySelector("tbody tr")!;
        Assert.Contains("Reader, Support", row.TextContent, StringComparison.Ordinal);
        Assert.Equal("Locked", row.QuerySelector(".adminkit-status-chip")!.TextContent.Trim());
        Assert.Equal("admins/" + _id, row.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Expired", tables[1].QuerySelector("tbody tr")!.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Revoke_needs_a_confirmation()
    {
        var invitation = Guid.NewGuid();
        _admins.Invitations.Add(new AdminInvitationSummary(invitation, "bob@example.com", [], Time.GetUtcNow(), Time.GetUtcNow().AddDays(1), Expired: false));
        RenderDialogs();
        var page = Render<AdminList>();

        page.Find("[data-action='revoke']").Click();
        Assert.Contains("bob@example.com", DialogText(), StringComparison.Ordinal);
        Answer(false);
        Assert.Empty(_admins.Calls);
        page.Find("[data-action='revoke']").Click();
        Answer(true);

        page.WaitForAssertion(() => Assert.Equal([$"revoke {invitation}"], _admins.Calls));
    }

    [Fact]
    public void An_invitation_shows_its_link_once_with_the_token_in_the_fragment()
    {
        var page = Render<AdminInvite>();

        page.Find(".adminkit-invite-email input").Change("new@example.com");
        page.Find($"[data-role='{Reader}'] input").Change(true);
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        Assert.Equal([$"invite new@example.com [{Reader}]"], _admins.Calls);
        var link = page.Find(".adminkit-invite-link input").GetAttribute("value");
        Assert.Equal(Services.GetRequiredService<NavigationManager>().BaseUri + "invite#t=" + _admins.Token, link);
        Assert.DoesNotContain("?", link, StringComparison.Ordinal);

        page.Find("[data-action='invite-another']").Click();
        Assert.Empty(page.FindAll(".adminkit-invite-link"));
    }

    [Theory]
    [InlineData("EmailTaken", "An admin with this email already exists.")]
    [InlineData("EmailInvalid", "Enter a valid email address.")]
    public void An_invitation_error_shows_its_text(string error, string text)
    {
        _admins.NextError = new AdminAccountException(Enum.Parse<AdminAccountError>(error), "x");
        var page = Render<AdminInvite>();

        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        Assert.Equal(text, page.Find(".adminkit-admin-error").TextContent.Trim());
        Assert.Empty(page.FindAll(".adminkit-invite-link"));
    }

    [Fact]
    public void The_own_account_has_no_deactivate_or_delete()
    {
        _admins.Details[_id] = Details(isSelf: true);

        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));

        Assert.Empty(page.FindAll("[data-action='deactivate']"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
        Assert.Single(page.FindAll(".adminkit-admin-self"));
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("delete")]
    [InlineData("sign-out-everywhere")]
    [InlineData("reset-mfa")]
    public void An_action_runs_only_after_its_confirmation_and_sends_the_version_that_was_read(string action)
    {
        _admins.Details[_id] = Details();
        RenderDialogs();
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));

        page.Find("[data-action='" + action + "']").Click();
        Assert.Contains("Test Admin", DialogText(), StringComparison.Ordinal);
        Answer(false);
        Assert.Empty(_admins.Calls);

        page.Find("[data-action='" + action + "']").Click();
        Answer(true);

        var expected = action switch
        {
            "sign-out-everywhere" => "sign-out",
            _ => action,
        };
        page.WaitForAssertion(() => Assert.Equal([$"{expected} {_id} v7"], _admins.Calls));
    }

    [Fact]
    public void A_deactivated_admin_can_be_reactivated_and_a_locked_one_unlocked()
    {
        _admins.Details[_id] = Details(status: AdminAccountStatus.Deactivated);
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));
        Assert.Single(page.FindAll("[data-action='reactivate']"));
        Assert.Empty(page.FindAll("[data-action='deactivate']"));
        Assert.Empty(page.FindAll("[data-action='unlock']"));

        _admins.Details[_id] = Details(status: AdminAccountStatus.Locked);
        var locked = Render<AdminDetail>(p => p.Add(x => x.Id, _id));
        Assert.Single(locked.FindAll("[data-action='unlock']"));
    }

    [Fact]
    public void A_password_reset_shows_its_link_once()
    {
        _admins.Details[_id] = Details();
        RenderDialogs();
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));

        page.Find("[data-action='reset-password']").Click();
        Answer(true);

        page.WaitForAssertion(() => Assert.Equal(Services.GetRequiredService<NavigationManager>().BaseUri + "reset-password#t=" + _admins.Token, page.Find(".adminkit-reset-link input").GetAttribute("value")));
        page.Find("[data-action='unlock'], [data-action='sign-out-everywhere']").Click();
        Assert.Empty(page.FindAll(".adminkit-reset-link"));
    }

    [Theory]
    [InlineData("LastSuperAdmin", "At least one active admin must keep the SuperAdmin role.")]
    [InlineData("Concurrency", "The admin was changed by another admin. Reload the page.")]
    [InlineData("Self", "You cannot deactivate or delete your own account.")]
    public void A_rule_error_shows_its_text(string error, string text)
    {
        _admins.Details[_id] = Details();
        _admins.NextError = new AdminAccountException(Enum.Parse<AdminAccountError>(error), "x");
        RenderDialogs();
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));

        page.Find("[data-action='deactivate']").Click();
        Answer(true);

        page.WaitForAssertion(() => Assert.Equal(text, page.Find(".adminkit-admin-error").TextContent.Trim()));
    }

    [Fact]
    public void Save_sets_the_roles_and_a_role_rule_error_shows_its_text()
    {
        _admins.Details[_id] = Details();
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, _id));

        page.Find($"[data-role='{Reader}'] input").Change(true);
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();
        Assert.Equal(_id, Assert.Single(_assignments.Sets).AdminId);
        Assert.Equal([Reader], _assignments.Sets[0].Roles);

        _assignments.NextError = new AdminRoleException(AdminRoleError.LastSuperAdmin, "x");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();
        Assert.Equal("At least one active admin must keep the SuperAdmin role.", page.Find(".adminkit-admin-error").TextContent.Trim());
    }

    [Fact]
    public void An_unknown_admin_says_so()
    {
        var page = Render<AdminDetail>(p => p.Add(x => x.Id, Guid.NewGuid()));

        Assert.Single(page.FindAll(".adminkit-admin-not-found"));
    }

    private AdminDetails Details(bool isSelf = false, AdminAccountStatus status = AdminAccountStatus.Active) =>
        new(_id, "ann@example.com", "Test Admin", [], MfaEnabled: true, status, Time.GetUtcNow(), null, Version: 7, isSelf);
}
