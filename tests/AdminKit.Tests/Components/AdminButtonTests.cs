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

    [Fact]
    public void Only_aria_and_data_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object>
        {
            ["aria-label"] = "Save it",
            ["data-test"] = "x",
            ["class"] = "evil",
            ["style"] = "color:red",
            ["type"] = "submit",
            ["color"] = "Error",
            ["onclick"] = "alert(1)",
        };

        var element = Render<AdminButton>(p => p.Add(x => x.AdditionalAttributes, attributes).AddChildContent("Save")).Find("button");

        Assert.Equal("Save it", element.GetAttribute("aria-label"));
        Assert.Equal("x", element.GetAttribute("data-test"));
        Assert.DoesNotContain("evil", element.ClassList);
        Assert.Contains("mud-button-outlined", element.ClassList);
        Assert.Null(element.GetAttribute("style"));
        Assert.Null(element.GetAttribute("onclick"));
        Assert.NotEqual("submit", element.GetAttribute("type"));
    }
}
