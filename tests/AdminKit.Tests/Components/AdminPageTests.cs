using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminPageTests : ShellTestContext
{
    [Fact]
    public void Renders_the_title_as_a_MudBlazor_component_and_not_a_plain_tag()
    {
        // ADR-0010: without "@using MudBlazor" the tag compiles to a plain element.
        var page = Render<AdminPage>(p => p.Add(x => x.Title, "Users"));

        var title = page.Find("h1");
        Assert.Contains("mud-typography", title.ClassList);
        Assert.Equal("Users", title.TextContent.Trim());
        Assert.DoesNotContain("<MudText", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_the_actions_and_the_content()
    {
        var page = Render<AdminPage>(p => p
            .Add(x => x.Title, "Users")
            .Add(x => x.Actions, "<button id=\"add\">Add</button>")
            .AddChildContent("<p id=\"body\">Content</p>"));

        Assert.Equal("Add", page.Find(".adminkit-page-actions #add").TextContent);
        Assert.Equal("Content", page.Find("#body").TextContent);
    }

    [Fact]
    public void Without_actions_there_is_no_actions_element()
    {
        var page = Render<AdminPage>(p => p.Add(x => x.Title, "Users"));

        Assert.Empty(page.FindAll(".adminkit-page-actions"));
    }

    [Fact]
    public void Renders_the_subtitle_under_the_title()
    {
        var page = Render<AdminPage>(p => p.Add(x => x.Title, "Users").Add(x => x.Subtitle, "The accounts of the app."));

        Assert.Equal("The accounts of the app.", page.Find(".adminkit-page-heading .adminkit-page-subtitle").TextContent.Trim());
    }

    [Fact]
    public void Without_a_subtitle_there_is_no_subtitle_element()
    {
        var page = Render<AdminPage>(p => p.Add(x => x.Title, "Users"));

        Assert.Empty(page.FindAll(".adminkit-page-subtitle"));
    }
}
