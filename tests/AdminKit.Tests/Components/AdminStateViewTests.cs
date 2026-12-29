using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminStateViewTests : ShellTestContext
{
    [Fact]
    public void Ready_shows_the_content_only()
    {
        var view = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Ready).AddChildContent("<p id=\"c\">Data</p>"));

        Assert.Equal("Data", view.Find("#c").TextContent);
        Assert.Empty(view.FindAll(".adminkit-state"));
    }

    [Fact]
    public void Loading_shows_a_progress_bar_and_no_content()
    {
        var view = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Loading).AddChildContent("<p id=\"c\">Data</p>"));

        Assert.NotEmpty(view.FindAll(".adminkit-state-loading"));
        Assert.Empty(view.FindAll("#c"));
    }

    [Fact]
    public void Empty_shows_the_default_text_or_the_given_text_and_an_optional_next_step()
    {
        var plain = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Empty));
        Assert.Equal("Nothing to show yet.", plain.Find(".adminkit-state-empty p").TextContent.Trim());
        Assert.Empty(plain.FindAll(".adminkit-state-empty a"));

        var custom = Render<AdminStateView>(p => p
            .Add(x => x.State, AdminViewState.Empty)
            .Add(x => x.EmptyText, "No orders.")
            .Add(x => x.EmptyAction, "Add an order")
            .Add(x => x.EmptyHref, "orders/new"));
        Assert.Equal("No orders.", custom.Find(".adminkit-state-empty p").TextContent.Trim());
        var link = custom.Find(".adminkit-state-empty a");
        Assert.Equal("orders/new", link.GetAttribute("href"));
        Assert.Equal("Add an order", link.TextContent.Trim());
    }

    [Fact]
    public void Error_shows_the_text_and_the_reference_and_try_again_only_with_a_handler()
    {
        var without = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Error).Add(x => x.Reference, "abc123"));
        Assert.Contains("Reference: abc123", without.Find(".adminkit-state-reference").TextContent, StringComparison.Ordinal);
        Assert.Contains("An error occurred", without.Find(".adminkit-state-text").TextContent, StringComparison.Ordinal);
        Assert.Empty(without.FindAll(".adminkit-state-error button"));

        var retries = 0;
        var with = Render<AdminStateView>(p => p
            .Add(x => x.State, AdminViewState.Error)
            .Add(x => x.ErrorText, "Could not load orders.")
            .Add(x => x.OnRetry, () => retries++));
        Assert.Equal("Could not load orders.", with.Find(".adminkit-state-text").TextContent.Trim());
        Assert.Empty(with.FindAll(".adminkit-state-reference"));
        with.Find(".adminkit-state-error button").Click();
        Assert.Equal(1, retries);
    }

    [Fact]
    public void Loading_is_a_skeleton_with_a_status_role_and_the_loading_name()
    {
        var view = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Loading));

        var box = view.Find(".adminkit-state-loading");
        Assert.Equal("status", box.GetAttribute("role"));
        Assert.Equal("Loading", box.QuerySelector(".adminkit-sr-only")?.TextContent);
        Assert.Equal(3, view.FindAll(".adminkit-skeleton").Count);
        Assert.Empty(view.FindAll(".mud-progress-linear"));
    }

    [Fact]
    public void Empty_shows_an_icon_and_a_slot_for_the_next_step()
    {
        var clicks = 0;
        var view = Render<AdminStateView>(p => p
            .Add(x => x.State, AdminViewState.Empty)
            .Add(x => x.EmptyActionContent, b =>
            {
                b.OpenComponent<AdminButton>(0);
                b.AddComponentParameter(1, nameof(AdminButton.OnClick), Microsoft.AspNetCore.Components.EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => clicks++));
                b.AddComponentParameter(2, nameof(AdminButton.ChildContent), (Microsoft.AspNetCore.Components.RenderFragment)(c => c.AddContent(0, "Add one")));
                b.CloseComponent();
            }));

        Assert.Equal("true", view.Find(".adminkit-empty-icon").GetAttribute("aria-hidden"));
        view.Find(".adminkit-state-empty button").Click();
        Assert.Equal(1, clicks);

        var custom = Render<AdminStateView>(p => p.Add(x => x.State, AdminViewState.Empty).Add(x => x.EmptyIcon, MudBlazor.Icons.Material.Filled.Star));
        Assert.Contains(MudBlazor.Icons.Material.Filled.Star[8..24], custom.Find(".adminkit-empty-icon").InnerHtml, StringComparison.Ordinal);
    }
}
