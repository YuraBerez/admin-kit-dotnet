using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Users;

/// <summary>The action bars of the user list (row and bulk) and of the user detail page, with the built-in user actions.</summary>
public sealed class UserActionPageTests : UserShellContext
{
    private static readonly AdminUserDetails Ada = new() { Id = "c-1", DisplayName = "Ada Customer", Email = "ada@example.com" };

    private readonly Guid _admin = Guid.NewGuid();
    private bool _popovers;

    public UserActionPageTests()
    {
        UseUserActions();
        UserService.List = (type, _) => new AdminUserList
        {
            Items = [new() { Id = type.Key[0] + "-1", DisplayName = "One" }, new() { Id = type.Key[0] + "/2", DisplayName = "Two" }, new() { Id = type.Key[0] + "-3", DisplayName = "Three" }],
            TotalCount = 3,
        };
        UserService.Find = (type, id) => id == Ada.Id ? Ada : type.Key == "partner" && id == "p-1" ? new AdminUserDetails { Id = "p-1", DisplayName = "Pat" } : null;
    }

    [Fact]
    public void The_list_shows_the_selection_and_the_row_actions_of_the_capabilities_and_permissions()
    {
        SignIn("users.customer.read", "users.customer.block", "users.customer.reset_password");

        var page = RenderList("customer");

        // Without a selection the bulk bar is hidden and a hint says what to do; a checked user shows the count and the bar.
        Assert.Empty(page.FindAll(".adminkit-users-bulk .adminkit-action"));
        Assert.Equal("Select users to run an action on them.", page.Find(".adminkit-users-selected").TextContent.Trim());
        Assert.Equal(3, page.FindAll(".adminkit-user-select").Count);
        Assert.Equal(["Select One", "Select Two", "Select Three"], page.FindAll(".adminkit-user-select input").Select(i => i.GetAttribute("aria-label") ?? i.ParentElement?.GetAttribute("aria-label")));
        Assert.Equal("Actions", page.FindAll("[data-users=list] thead th")[^1].TextContent.Trim());
        Assert.All(page.FindAll("td.adminkit-col-actions"), td => Assert.Equal(["Block", "Unblock", "Send password reset"], Buttons(td)));

        Check(page, 0);
        Assert.Equal("1 selected on this page", page.Find(".adminkit-users-selected").TextContent.Trim());
        Assert.Equal(["Block", "Unblock"], Buttons(page.Find(".adminkit-users-bulk")));
    }

    [Fact]
    public void Without_an_action_permission_the_list_has_no_selection_and_no_actions_column()
    {
        SignIn("users.customer.read", "users.customer.reset_password");

        var page = RenderList("customer");

        Assert.Empty(page.FindAll(".adminkit-users-bulk"));
        Assert.Empty(page.FindAll(".adminkit-user-select"));
        Assert.All(page.FindAll("td.adminkit-col-actions"), td => Assert.Equal(["Send password reset"], Buttons(td)));
    }

    [Fact]
    public void With_read_only_the_list_has_no_actions_column()
    {
        SignIn("users.customer.read");

        var page = RenderList("customer");

        Assert.Empty(page.FindAll(".adminkit-col-actions"));
        Assert.DoesNotContain("Actions", page.Find("[data-users=list] thead").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_read_only_type_has_no_actions()
    {
        SignIn("users.partner.read", "users.customer.block");

        var page = RenderList("partner");

        Assert.Empty(page.FindAll(".adminkit-users-bulk"));
        Assert.Empty(page.FindAll(".adminkit-action"));
    }

    [Fact]
    public void A_bulk_block_runs_the_selected_users_with_the_reason_and_reloads_the_list()
    {
        SignIn("users.customer.read", "users.customer.block");
        var page = RenderList("customer");

        Check(page, 0);
        Check(page, 1);
        page.Find(".adminkit-users-bulk [data-adminkit-action='users.customer.block']").Click();
        Assert.Contains("2", page.Find(".adminkit-action-confirm").TextContent, StringComparison.Ordinal);
        page.Find(".adminkit-action-reason input").Input(" spam wave ");
        page.Find(".adminkit-action-run").Click();

        page.WaitForAssertion(() => Assert.Equal([("customer", "c-1", "block", "spam wave"), ("customer", "c/2", "block", "spam wave")], UserService.ActionWrites));
        page.WaitForAssertion(() => Assert.Equal(2, UserService.Searches.Count));
        Assert.Equal("Done: 2. Failed: 0. Not allowed: 0.", page.Find(".adminkit-users-bulk .adminkit-action-message").TextContent.Trim());
        Assert.Equal(["users.customer.block", "users.customer.block"], Audit.Entries.Select(e => e.Entry.Action));
    }

    [Fact]
    public async Task A_slow_load_that_a_newer_one_replaced_does_not_change_what_select_all_selects()
    {
        SignIn("users.customer.read", "users.customer.block");
        var slow = new TaskCompletionSource<AdminUserList>();
        var calls = 0;
        UserService.ListAsync = _ => ++calls == 1
            ? slow.Task
            : Task.FromResult(new AdminUserList { Items = [new() { Id = "new-1", DisplayName = "New" }], TotalCount = 1 });
        var page = RenderList("customer");

        // A status change starts a second load while the first one still waits.
        await page.InvokeAsync(() => page.FindComponents<MudSelect<string>>().First(s => s.Instance.Class == "adminkit-users-status").Instance.ValueChanged.InvokeAsync("blocked"));
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".adminkit-user-select")));

        // The old load ends late with other users: they must not reach the selection.
        slow.SetResult(new AdminUserList { Items = [new() { Id = "old-1", DisplayName = "Old" }, new() { Id = "old-2", DisplayName = "Older" }], TotalCount = 2 });
        await Task.Delay(50, CancellationToken.None);
        page.Find(".adminkit-users-select-all input").Change(true);

        Assert.Equal("1 selected on this page", page.Find(".adminkit-users-selected").TextContent.Trim());
        page.Find(".adminkit-users-bulk [data-adminkit-action='users.customer.unblock']").Click();
        Assert.Contains("1", page.Find(".adminkit-action-confirm").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Select_all_selects_every_user_of_the_page()
    {
        SignIn("users.customer.read", "users.customer.block");
        var page = RenderList("customer");

        page.Find(".adminkit-users-select-all input").Change(true);
        Assert.Equal("3 selected on this page", page.Find(".adminkit-users-selected").TextContent.Trim());
        page.Find(".adminkit-users-bulk [data-adminkit-action='users.customer.unblock']").Click();

        Assert.Contains("3", page.Find(".adminkit-action-confirm").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_action_keeps_its_result_after_the_list_reloads()
    {
        SignIn("users.customer.read", "users.customer.reset_password");
        UserService.WriteResult = AdminUserResult.Conflict();
        var page = RenderList("customer");

        page.FindAll("[data-adminkit-action='users.customer.reset_password']")[2].Click();
        page.Find(".adminkit-action-reason input").Input("asked");
        page.Find(".adminkit-action-run").Click();

        page.WaitForAssertion(() => Assert.Equal(2, UserService.Searches.Count));
        Assert.Equal([("customer", "c-3", "reset_password", "asked")], UserService.ActionWrites);
        var result = page.FindAll("td.adminkit-col-actions")[2].QuerySelector(".adminkit-action-result")!;
        Assert.Equal("The user is already in this state, or the change conflicts with the current data.", result.TextContent.Trim());
    }

    [Fact]
    public void The_detail_page_shows_the_row_actions_and_reloads_the_user_after_a_run()
    {
        SignIn("users.customer.read", "users.customer.block", "users.customer.reset_password");
        var page = RenderDetail("customer", Ada.Id);

        Assert.Equal(["Block", "Unblock", "Send password reset"], Buttons(page.Find(".adminkit-actions")));

        page.Find("[data-adminkit-action='users.customer.block']").Click();
        page.Find(".adminkit-action-reason input").Input("fraud");
        page.Find(".adminkit-action-run").Click();

        page.WaitForAssertion(() => Assert.Equal(2, UserService.Finds.Count));
        Assert.Equal([("customer", "c-1", "block", "fraud")], UserService.ActionWrites);
        Assert.Equal("The user is blocked. Open sessions end when the app checks them next.", page.Find(".adminkit-action-result").TextContent.Trim());
    }

    [Fact]
    public void The_detail_page_of_a_read_only_type_or_an_unknown_user_has_no_actions()
    {
        SignIn("users.customer.read", "users.customer.block", "users.partner.read");

        Assert.Empty(RenderDetail("partner", "p-1").FindAll(".adminkit-action"));
        Assert.Empty(RenderDetail("customer", "c-404").FindAll(".adminkit-action"));
    }

    private static List<string> Buttons(AngleSharp.Dom.IElement root) => [.. root.QuerySelectorAll(".adminkit-action").Select(b => b.TextContent.Trim())];

    private static void Check(IRenderedComponent<UserList> page, int row) => page.FindAll(".adminkit-user-select input")[row].Change(true);

    private void SignIn(params string[] permissions)
    {
        AdminState.Set(Principals.Admin(_admin, true));
        Grants.Clear(_admin);
        Grants.Custom(_admin, permissions);
    }

    private void Popovers()
    {
        if (!_popovers)
        {
            Render<MudPopoverProvider>();
            _popovers = true;
        }
    }

    private IRenderedComponent<UserList> RenderList(string type)
    {
        Popovers();
        Services.GetRequiredService<NavigationManager>().NavigateTo("users/" + type);
        return Render<UserList>(p => p.Add(c => c.Type, type));
    }

    private IRenderedComponent<UserDetail> RenderDetail(string type, string id)
    {
        Popovers();
        Services.GetRequiredService<NavigationManager>().NavigateTo($"users/{type}/details?id={Uri.EscapeDataString(id)}");
        return Render<UserDetail>(p => p.Add(c => c.Type, type));
    }
}
