using AdminKit.Components;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Components;

public sealed class AdminAuthorizeViewTests : ShellTestContext
{
    private readonly Guid _admin = Guid.NewGuid();

    public AdminAuthorizeViewTests() => AdminState.Set(Principals.Admin(_admin));

    [Fact]
    public void Renders_the_content_with_the_permission()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);

        var view = Render<AdminAuthorizeView>(p => p
            .Add(v => v.Permission, EvaluatorKit.Read)
            .AddChildContent("<b class=\"yes\">yes</b>")
            .Add(v => v.NotAuthorized, "<b class=\"no\">no</b>"));

        Assert.Single(view.FindAll(".yes"));
        Assert.Empty(view.FindAll(".no"));
    }

    [Theory]
    [InlineData(EvaluatorKit.Write)]
    [InlineData(EvaluatorKit.Secret)]
    public void Renders_not_authorized_without_the_permission_or_without_mfa(string permission)
    {
        Grants.Custom(_admin, EvaluatorKit.Read, EvaluatorKit.Secret);

        var view = Render<AdminAuthorizeView>(p => p
            .Add(v => v.Permission, permission)
            .AddChildContent("<b class=\"yes\">yes</b>")
            .Add(v => v.NotAuthorized, "<b class=\"no\">no</b>"));

        Assert.Empty(view.FindAll(".yes"));
        Assert.Single(view.FindAll(".no"));
    }

    [Fact]
    public void A_new_permission_shows_nothing_until_its_check_completes()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var view = Render<AdminAuthorizeView>(p => p
            .Add(v => v.Permission, EvaluatorKit.Read)
            .AddChildContent("<b class=\"yes\">yes</b>")
            .Add(v => v.NotAuthorized, "<b class=\"no\">no</b>"));
        Assert.Single(view.FindAll(".yes"));

        // The next check waits for a slow database read.
        var gate = new TaskCompletionSource();
        Grants.Gate = gate.Task;
        Services.GetRequiredService<AdminKit.Authorization.AdminPermissionCache>().Invalidate();
        view.Render(p => p.Add(v => v.Permission, EvaluatorKit.Write));

        Assert.Empty(view.FindAll(".yes"));
        Assert.Empty(view.FindAll(".no"));
        gate.SetResult();
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".no")));
        Assert.Empty(view.FindAll(".yes"));
    }

    [Fact]
    public void Renders_nothing_without_the_permission_and_without_not_authorized_content()
    {
        var view = Render<AdminAuthorizeView>(p => p.Add(v => v.Permission, EvaluatorKit.Read).AddChildContent("<b class=\"yes\">yes</b>"));

        Assert.Equal(string.Empty, view.Markup.Trim());
    }

    [Fact]
    public void Renders_again_after_a_committed_role_change()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var view = Render<AdminAuthorizeView>(p => p
            .Add(v => v.Permission, EvaluatorKit.Read)
            .AddChildContent("<b class=\"yes\">yes</b>")
            .Add(v => v.NotAuthorized, "<b class=\"no\">no</b>"));
        Assert.Single(view.FindAll(".yes"));

        Grants.Clear(_admin);
        PublishRoleChange();
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".no")));

        Grants.Custom(_admin, EvaluatorKit.Read);
        PublishRoleChange();
        view.WaitForAssertion(() => Assert.Single(view.FindAll(".yes")));
    }

    [Fact]
    public void A_disposed_view_no_longer_listens()
    {
        Grants.Custom(_admin, EvaluatorKit.Read);
        var view = Render<AdminAuthorizeView>(p => p.Add(v => v.Permission, EvaluatorKit.Read).AddChildContent("<b class=\"yes\">yes</b>"));
        var reads = Grants.Reads;

        view.Instance.Dispose();
        PublishRoleChange();

        Assert.Equal(reads, Grants.Reads);
    }
}
