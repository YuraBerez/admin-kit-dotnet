using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminThemeSwitchTests : ShellTestContext
{
    [Fact]
    public void The_switch_is_a_group_of_three_labelled_buttons_with_automatic_pressed()
    {
        var cut = Render<AdminThemeSwitch>();

        Assert.Equal("Colour theme", cut.Find("div.adminkit-theme-switch").GetAttribute("aria-label"));
        var buttons = cut.FindAll("button[data-adminkit-theme]");
        Assert.Equal(["auto", "light", "dark"], buttons.Select(b => b.GetAttribute("data-adminkit-theme")));
        Assert.All(buttons, b => Assert.Equal("button", b.GetAttribute("type")));
        Assert.Equal(["Automatic (system setting)", "Light", "Dark"], buttons.Select(b => b.GetAttribute("aria-label")));
        Assert.Equal(["true", "false", "false"], buttons.Select(b => b.GetAttribute("aria-pressed")));
    }

    [Fact]
    public void A_host_can_hide_the_switch()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin", ShowThemeSwitch = false }));

        var cut = Render<AdminThemeSwitch>();

        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void The_app_bar_has_the_switch()
    {
        AdminState.Set(Authorization.Principals.Admin(Guid.NewGuid()));
        var layout = Render<Microsoft.AspNetCore.Components.LayoutView>(p => p.Add(l => l.Layout, typeof(AdminLayout)));

        Assert.Single(layout.FindAll(".adminkit-appbar .adminkit-theme-switch"));
    }
}
