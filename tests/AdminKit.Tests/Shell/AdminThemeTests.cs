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

        Assert.True(AdminTheme.Contrast(theme.LightPrimary, "#FFFFFF") >= 4.5, theme.LightPrimary);
        Assert.True(AdminTheme.Contrast(theme.DarkPrimary, "#18181B") >= 4.5, theme.DarkPrimary);
        Assert.True(AdminTheme.Contrast(theme.LightPrimary, theme.LightOnPrimary) >= 4.5, theme.LightPrimary + " / " + theme.LightOnPrimary);
        Assert.True(AdminTheme.Contrast(theme.DarkPrimary, theme.DarkOnPrimary) >= 4.5, theme.DarkPrimary + " / " + theme.DarkOnPrimary);
    }

    [Fact]
    public void The_token_style_sets_the_light_tokens_on_root_and_the_dark_tokens_under_the_colour_scheme()
    {
        var theme = new AdminTheme("#0F766E");

        Assert.StartsWith("<style>:root{color-scheme:light;--adminkit-radius-sm:4px;", theme.TokenStyle, StringComparison.Ordinal);
        Assert.Contains("--adminkit-primary:#0F766E;", theme.TokenStyle, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-color-scheme: dark){:root:not([data-theme=\"light\"]){color-scheme:dark;--adminkit-primary:" + theme.DarkPrimary + ";", theme.TokenStyle, StringComparison.Ordinal);
        // The theme switch: data-theme="dark" gets the same dark tokens without the media query.
        Assert.Contains(":root[data-theme=\"dark\"]{color-scheme:dark;--adminkit-primary:" + theme.DarkPrimary + ";", theme.TokenStyle, StringComparison.Ordinal);
        Assert.EndsWith("}</style>", theme.TokenStyle, StringComparison.Ordinal);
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

    // 20 host colours: dark, light, saturated and grey.
    public static TheoryData<string> HostColours() => new()
    {
        "#4F46E5", "#0F172A", "#FDE047", "#000000", "#FFFFFF", "#0F766E", "#DC2626", "#16A34A",
        "#2563EB", "#9333EA", "#EA580C", "#F59E0B", "#84CC16", "#06B6D4", "#EC4899", "#64748B",
        "#78350F", "#1E3A8A", "#A3E635", "#7F1D1D",
    };

    [Theory]
    [MemberData(nameof(HostColours))]
    public void A_primary_button_label_is_readable_at_rest_and_on_hover_in_both_modes(string color)
    {
        var theme = new AdminTheme(color);

        Assert.True(AdminTheme.Contrast(theme.LightOnPrimary, theme.LightPrimary) >= 4.5, "light rest " + color);
        Assert.True(AdminTheme.Contrast(theme.LightOnPrimary, theme.LightHover) >= 4.5, "light hover " + color + " " + theme.LightHover);
        Assert.True(AdminTheme.Contrast(theme.DarkOnPrimary, theme.DarkPrimary) >= 4.5, "dark rest " + color);
        Assert.True(AdminTheme.Contrast(theme.DarkOnPrimary, theme.DarkHover) >= 4.5, "dark hover " + color + " " + theme.DarkHover);
    }

    [Fact]
    public void A_disabled_button_label_keeps_at_least_3_to_1_on_its_fill_in_both_modes()
    {
        var palette = new AdminTheme(null).Theme;

        foreach (var p in new MudBlazor.Palette[] { palette.PaletteLight, palette.PaletteDark })
        {
            var text = p.ActionDisabled.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex)[..7];
            var fill = p.ActionDisabledBackground.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex)[..7];
            Assert.True(AdminTheme.Contrast(text, fill) >= 3.0, text + " on " + fill);
        }
    }

    [Fact]
    public void A_danger_button_label_is_readable_at_rest_and_on_hover_in_both_modes()
    {
        var palette = new AdminTheme(null).Theme;

        foreach (var (error, label, hover) in new[]
        {
            (palette.PaletteLight.Error, palette.PaletteLight.ErrorContrastText, palette.PaletteLight.ErrorDarken),
            (palette.PaletteDark.Error, palette.PaletteDark.ErrorContrastText, palette.PaletteDark.ErrorDarken),
        })
        {
            var fill = error.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex)[..7];
            var text = label.ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex)[..7];
            var over = new MudBlazor.Utilities.MudColor(hover).ToString(MudBlazor.Utilities.MudColorOutputFormats.Hex)[..7];
            Assert.True(AdminTheme.Contrast(text, fill) >= 4.5, "rest " + fill + " " + text);
            Assert.True(AdminTheme.Contrast(text, over) >= 4.5, "hover " + over + " " + text);
        }
    }
}
