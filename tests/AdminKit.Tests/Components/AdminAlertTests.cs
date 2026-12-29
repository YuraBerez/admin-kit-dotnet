using AdminKit.Components;
using AdminKit.Tests.Shell;

namespace AdminKit.Tests.Components;

public sealed class AdminAlertTests : ShellTestContext
{
    [Theory]
    [InlineData(AdminAlertTone.Info, "mud-alert-text-info", "status")]
    [InlineData(AdminAlertTone.Success, "mud-alert-text-success", "status")]
    [InlineData(AdminAlertTone.Warning, "mud-alert-text-warning", "status")]
    [InlineData(AdminAlertTone.Error, "mud-alert-text-error", "alert")]
    public void Each_tone_has_one_look_and_one_role(AdminAlertTone tone, string expected, string role)
    {
        var alert = Render<AdminAlert>(p => p.Add(x => x.Tone, tone).AddChildContent("Message"));

        var element = alert.Find(".mud-alert");
        Assert.Contains(expected, element.ClassList);
        Assert.Contains("adminkit-alert-" + tone.ToString().ToLowerInvariant(), element.ClassList);
        Assert.Equal(role, element.GetAttribute("role"));
        Assert.Contains("Message", element.TextContent);
    }

    [Theory]
    [InlineData(AdminAlertTone.Warning, AdminAlertRole.Alert, "alert")]
    [InlineData(AdminAlertTone.Error, AdminAlertRole.Status, "status")]
    public void A_page_can_set_the_role(AdminAlertTone tone, AdminAlertRole role, string expected)
    {
        var alert = Render<AdminAlert>(p => p.Add(x => x.Tone, tone).Add(x => x.Role, role).AddChildContent("x"));

        Assert.Equal(expected, alert.Find(".mud-alert").GetAttribute("role"));
    }

    [Fact]
    public void The_default_tone_is_info()
    {
        Assert.Contains("mud-alert-text-info", Render<AdminAlert>(p => p.AddChildContent("x")).Find(".mud-alert").ClassList);
    }

    [Fact]
    public void Without_a_handler_there_is_no_close_button()
    {
        Assert.Empty(Render<AdminAlert>(p => p.AddChildContent("x")).FindAll("button"));
    }

    [Fact]
    public void With_a_handler_the_close_button_calls_it()
    {
        var closed = 0;
        var alert = Render<AdminAlert>(p => p.Add(x => x.OnDismiss, () => closed++).AddChildContent("x"));

        alert.Find("button").Click();

        Assert.Equal(1, closed);
    }

    [Fact]
    public void Only_aria_and_data_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object> { ["data-quiz"] = "status", ["style"] = "color:red", ["onclick"] = "alert(1)" };

        var alert = Render<AdminAlert>(p => p.Add(x => x.AdditionalAttributes, attributes).Add(x => x.Class, "my-hook").AddChildContent("x"));

        Assert.Contains("data-quiz=\"status\"", alert.Markup);
        Assert.DoesNotContain("color:red", alert.Markup);
        Assert.DoesNotContain("alert(1)", alert.Markup);
        Assert.Contains("my-hook", alert.Find(".mud-alert").ClassList);
    }
}
