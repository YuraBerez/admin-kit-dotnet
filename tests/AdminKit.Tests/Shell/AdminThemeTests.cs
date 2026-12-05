using AdminKit.Shell;

namespace AdminKit.Tests.Shell;

public sealed class AdminThemeTests
{
    [Fact]
    public void Without_a_brand_colour_the_default_is_used_in_light_mode()
    {
        var theme = new AdminTheme(null);

        Assert.Equal(AdminTheme.DefaultPrimary, theme.LightPrimary);
        Assert.Equal(AdminTheme.DefaultPrimary, theme.Theme.PaletteLight.Primary.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex).ToUpperInvariant());
        Assert.Equal("#FFFFFF", theme.LightOnPrimary);
    }

    [Fact]
    public void A_readable_brand_colour_stays_as_it_is_in_light_mode()
    {
        var theme = new AdminTheme("#0F766E");

        Assert.Equal("#0F766E", theme.LightPrimary);
        Assert.Equal("#FFFFFF", theme.LightOnPrimary);
    }

    [Theory]
    [InlineData("#4F46E5")]
    [InlineData("#0F172A")]
    [InlineData("#FDE047")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    public void Every_brand_colour_gets_readable_light_and_dark_variants(string color)
    {
        var theme = new AdminTheme(color);

        Assert.True(AdminTheme.Contrast(theme.LightPrimary, "#FFFFFF") >= 3.0, theme.LightPrimary);
        Assert.True(AdminTheme.Contrast(theme.DarkPrimary, "#18181B") >= 4.5, theme.DarkPrimary);
        Assert.True(AdminTheme.Contrast(theme.LightPrimary, theme.LightOnPrimary) >= 3.0, theme.LightPrimary + " / " + theme.LightOnPrimary);
        Assert.True(AdminTheme.Contrast(theme.DarkPrimary, theme.DarkOnPrimary) >= 4.5, theme.DarkPrimary + " / " + theme.DarkOnPrimary);
    }

    [Fact]
    public void The_sign_in_style_sets_the_light_and_dark_primary_tokens()
    {
        var theme = new AdminTheme("#0F766E");

        Assert.StartsWith("<style>.adminkit-signin{--adminkit-primary:#0F766E;", theme.SignInStyle, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-color-scheme: dark){.adminkit-signin{--adminkit-primary:" + theme.DarkPrimary + ";", theme.SignInStyle, StringComparison.Ordinal);
        Assert.EndsWith("}}</style>", theme.SignInStyle, StringComparison.Ordinal);
    }

    [Fact]
    public void The_app_bar_is_a_surface_and_not_the_primary_colour()
    {
        var theme = new AdminTheme(null).Theme;

        Assert.Equal(theme.PaletteLight.Surface, theme.PaletteLight.AppbarBackground);
        Assert.Equal(theme.PaletteDark.Surface, theme.PaletteDark.AppbarBackground);
    }

    [Theory]
    [InlineData("#0F766E", true)]
    [InlineData("#abcdef", true)]
    [InlineData("#abc", false)]
    [InlineData("0F766E", false)]
    [InlineData("#0F766Z", false)]
    [InlineData(null, false)]
    public void Only_six_digit_hex_colours_are_valid(string? value, bool valid) =>
        Assert.Equal(valid, AdminTheme.IsHexColor(value));
}
