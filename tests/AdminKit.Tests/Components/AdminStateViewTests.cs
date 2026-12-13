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
}
