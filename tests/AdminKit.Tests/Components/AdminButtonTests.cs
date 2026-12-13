using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminButtonTests : ShellTestContext
{
    [Theory]
    [InlineData(AdminButtonKind.Primary, "mud-button-filled-primary")]
    [InlineData(AdminButtonKind.Secondary, "mud-button-outlined")]
    [InlineData(AdminButtonKind.Danger, "mud-button-filled-error")]
    [InlineData(AdminButtonKind.Quiet, "mud-button-text")]
    public void Each_kind_has_one_look(AdminButtonKind kind, string expected)
    {
        var button = Render<AdminButton>(p => p.Add(x => x.Kind, kind).AddChildContent("Save"));

        var element = button.Find("button");
        Assert.Contains(expected, element.ClassList);
        Assert.Contains("adminkit-button-" + kind.ToString().ToLowerInvariant(), element.ClassList);
        Assert.Equal("Save", element.TextContent.Trim());
    }

    [Fact]
    public void The_default_kind_is_secondary_without_a_colour()
    {
        var element = Render<AdminButton>(p => p.AddChildContent("More")).Find("button");

        Assert.Contains("mud-button-outlined", element.ClassList);
        Assert.DoesNotContain("mud-button-outlined-error", element.ClassList);
    }

    [Fact]
    public void A_href_makes_a_link_and_a_click_calls_the_handler()
    {
        Assert.Equal("/x", Render<AdminButton>(p => p.Add(x => x.Href, "/x").AddChildContent("Go")).Find("a").GetAttribute("href"));
        var clicks = 0;
        var button = Render<AdminButton>(p => p.Add(x => x.OnClick, () => clicks++).AddChildContent("Go"));

        button.Find("button").Click();

        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_disabled_button_is_disabled_and_ignores_clicks()
    {
        var clicks = 0;
        var button = Render<AdminButton>(p => p.Add(x => x.Disabled, true).Add(x => x.OnClick, () => clicks++).AddChildContent("Go"));

        Assert.True(button.Find("button").HasAttribute("disabled"));
        Assert.Equal(0, clicks);
    }
}
