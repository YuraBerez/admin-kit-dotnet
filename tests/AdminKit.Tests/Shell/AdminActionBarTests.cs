using AdminKit.Modules;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminActionBarTests : ShellTestContext
{
    private static readonly AdminUserRef Customer = new("customer", "42");
    private readonly Guid _admin = Guid.NewGuid();
    private readonly FakeAuditLog _audit = new();
    private readonly List<string?> _reasons = [];

    public AdminActionBarTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Grants.Custom(_admin, EvaluatorKit.Read);
        // The real unit on the fake database: inside it the evaluator reads the grant store, not the cache.
        Services.AddSingleton<IAdminUnitOfWork>(sp => sp.GetRequiredService<AdminKit.Data.AdminUnitOfWork>());
        Services.AddSingleton<IAdminAuditLog>(_audit);
        Services.AddScoped<AdminActionRunner>();
    }

    [Fact]
    public void Shows_the_row_actions_of_the_user_type_and_the_permission_in_order()
    {
        Use(
            Action("test.block", title: "Block", order: 2),
            Action("test.note", title: "Note", order: 1, userType: "customer"),
            Action("test.supplier", title: "Supplier", userType: "supplier"),
            Action("test.secret", title: "Secret", permission: EvaluatorKit.Secret),
            Action("test.bulk", title: "Bulk", scope: AdminActionScope.Bulk));

        var bar = Render(Customer);

        Assert.Equal(["Note", "Block"], Buttons(bar));
    }

    [Fact]
    public void Bulk_shows_the_bulk_actions()
    {
        Use(Action("test.block", title: "Block"), Action("test.both", title: "Both", scope: AdminActionScope.RowAndBulk));

        Assert.Equal(["Both"], Buttons(RenderBulk([Customer, new("customer", "43")])));
    }

    [Fact]
    public void Bulk_renders_nothing_when_the_user_type_does_not_fit_every_target()
    {
        Use(Action("test.both", scope: AdminActionScope.Bulk, userType: "customer"));

        Assert.Equal(string.Empty, RenderBulk([Customer, new("supplier", "1")]).Markup.Trim());
    }

    [Fact]
    public void A_click_runs_the_action_shows_the_result_and_calls_OnCompleted()
    {
        var completed = 0;
        Use(Action("test.block", run: (_, _) => Task.FromResult(AdminActionResult.Success(message: "User blocked"))));
        var bar = Render<AdminActionBar<AdminUserRef>>(p => p.Add(b => b.Targets, [Customer]).Add(b => b.OnCompleted, () => completed++));

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("User blocked", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.Equal(1, completed);
        Assert.Equal(AdminAuditOutcome.Succeeded, Assert.Single(_audit.Entries).Result!.Outcome);
    }

    [Fact]
    public void A_confirmation_with_a_reason_runs_only_after_a_reason_and_cancel_runs_nothing()
    {
        Use(Action("test.block", requiresReason: true, requiresConfirmation: true));
        var bar = Render(Customer);

        bar.Find("[data-adminkit-action='test.block']").Click();
        Assert.Contains("Run \"Block\"?", bar.Find(".adminkit-action-confirm").TextContent, StringComparison.Ordinal);
        Assert.True(bar.Find(".adminkit-action-run").HasAttribute("disabled"));

        bar.Find(".adminkit-action-cancel").Click();
        Assert.Empty(bar.FindAll(".adminkit-action-confirm"));
        Assert.Empty(_reasons);

        bar.Find("[data-adminkit-action='test.block']").Click();
        bar.Find(".adminkit-action-reason input").Input("  fraud  ");
        bar.Find(".adminkit-action-run").Click();

        bar.WaitForAssertion(() => Assert.Equal(["fraud"], _reasons));
        Assert.Equal("The action is done.", bar.Find(".adminkit-action-result").TextContent.Trim());
        Assert.Empty(bar.FindAll(".adminkit-action-confirm"));
    }

    [Fact]
    public void A_returned_failure_shows_its_module_text()
    {
        Use(Action("test.block", run: (_, _) => Task.FromResult(AdminActionResult.Failure("The user is already blocked."))));
        var bar = Render(Customer);

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("The user is already blocked.", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.Contains("mud-alert-text-error", bar.Find(".adminkit-action-result").ClassName, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_shows_the_general_error_text_only()
    {
        Use(Action("test.block", run: (_, _) => throw new InvalidOperationException("secret=abc")));
        var bar = Render(Customer);

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("The action could not be done. Try again later.", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.DoesNotContain("secret", bar.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_denial_after_the_render_shows_the_access_text_and_keeps_the_page()
    {
        Use(Action("test.block"));
        var bar = Render(Customer);
        Grants.Clear(_admin); // no committed role change event: the bar still shows the button

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("You do not have the permission for this action.", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.Empty(bar.FindAll(".adminkit-forbidden-step-up"));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void MfaRequired_shows_a_step_up_link_and_does_not_navigate()
    {
        Use(Action("test.block", run: (_, _) => throw new AdminForbiddenException(EvaluatorKit.Secret, AdminForbiddenReason.MfaRequired)));
        var navigation = Services.GetRequiredService<NavigationManager>();
        var before = navigation.Uri;
        var bar = Render(Customer);

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("This action needs a session with two-factor sign-in.", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.StartsWith("step-up?ReturnUrl=", bar.Find("a.adminkit-forbidden-step-up").GetAttribute("href"), StringComparison.Ordinal);
        Assert.Equal(before, navigation.Uri);
    }

    [Fact]
    public void Bulk_shows_a_summary_with_the_first_failure_texts()
    {
        Use(Action("test.block", scope: AdminActionScope.Bulk, run: (c, _) => Task.FromResult(c.Target.UserId == "2"
            ? AdminActionResult.Failure("Already blocked")
            : AdminActionResult.Success())));
        var bar = RenderBulk([new("customer", "1"), new("customer", "2"), new("customer", "3")]);

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal(
            ["Done: 2. Failed: 1. Not allowed: 0.", "Already blocked"],
            bar.FindAll(".adminkit-action-message").Select(d => d.TextContent.Trim())));
    }

    [Fact]
    public async Task Disposing_the_bar_during_a_bulk_run_stops_after_the_current_target()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var ran = new List<string>();
        var token = CancellationToken.None;
        Use(Action("test.block", scope: AdminActionScope.Bulk, run: async (c, ct) =>
        {
            ran.Add(c.Target.UserId);
            token = ct;
            started.TrySetResult();
            await gate.Task; // the current target ignores the token and completes
            return AdminActionResult.Success();
        }));
        var bar = RenderBulk([new("customer", "1"), new("customer", "2"), new("customer", "3")]);

        bar.Find("[data-adminkit-action='test.block']").Click();
        await started.Task;
        await DisposeComponentsAsync(); // a closed circuit disposes the bar
        gate.SetResult();

        // The bar disposes the source of the run token when the whole run is over, after the loop of targets
        // has ended: from then on a read of the wait handle throws. Wait for that, so that targets 2 and 3
        // had their chance to start.
        Assert.True(SpinWait.SpinUntil(() => RunIsOver(token), TimeSpan.FromSeconds(10)));
        Assert.Equal(["1"], ran);
        Assert.Equal(["1"], _audit.Entries.Select(e => e.Entry.TargetId));
        Assert.Equal(AdminAuditOutcome.Succeeded, Assert.Single(_audit.Entries).Result!.Outcome);
    }

    [Fact]
    public void Bulk_over_the_limit_shows_the_limit_and_runs_nothing()
    {
        Use(Action("test.block", scope: AdminActionScope.Bulk));
        var bar = RenderBulk([.. Enumerable.Range(0, 101).Select(i => new AdminUserRef("customer", i.ToString(System.Globalization.CultureInfo.InvariantCulture)))]);

        bar.Find("[data-adminkit-action='test.block']").Click();

        bar.WaitForAssertion(() => Assert.Equal("Select at most 100 users for one action. Nothing was changed.", bar.Find(".adminkit-action-result").TextContent.Trim()));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public void An_action_goes_after_a_role_change_that_removes_its_permission()
    {
        Use(Action("test.block"));
        var bar = Render(Customer);
        Assert.Equal(["Block"], Buttons(bar));

        Grants.Clear(_admin);
        PublishRoleChange();

        bar.WaitForAssertion(() => Assert.Equal(string.Empty, bar.Markup.Trim()));
    }

    private static bool RunIsOver(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    private AdminActionDefinition<AdminUserRef> Action(
        string id,
        string title = "Block",
        string permission = EvaluatorKit.Read,
        AdminActionScope scope = AdminActionScope.Row,
        string? userType = null,
        int order = 0,
        bool requiresReason = false,
        bool requiresConfirmation = false,
        Func<AdminActionContext<AdminUserRef>, CancellationToken, Task<AdminActionResult>>? run = null) =>
        ActionKit.Action(id, permission, scope, userType, title, order, requiresReason, requiresConfirmation, run ?? ((c, _) =>
        {
            _reasons.Add(c.Reason);
            return Task.FromResult(AdminActionResult.Success());
        }));

    private static IEnumerable<string> Buttons(IRenderedComponent<AdminActionBar<AdminUserRef>> bar) => bar.FindAll(".adminkit-action").Select(b => b.TextContent.Trim());

    private IRenderedComponent<AdminActionBar<AdminUserRef>> Render(AdminUserRef user) => Render<AdminActionBar<AdminUserRef>>(p => p.Add(b => b.Targets, [user]));

    private IRenderedComponent<AdminActionBar<AdminUserRef>> RenderBulk(IReadOnlyList<AdminUserRef> targets) =>
        Render<AdminActionBar<AdminUserRef>>(p => p.Add(b => b.Targets, targets).Add(b => b.Bulk, true));

    private void Use(params AdminActionDefinition<AdminUserRef>[] actions) => Services.AddSingleton(SlotKit.Catalog(b =>
    {
        foreach (var action in actions)
        {
            b.AddAction(action);
        }
    }));
}
