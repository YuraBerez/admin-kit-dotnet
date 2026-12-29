using System.Text.RegularExpressions;
using AdminKit.Shell;

namespace AdminKit.Tests.Shell;

public sealed class DesignTokenTests
{
    private static readonly string[] Brands = ["#4F46E5", "#0F766E", "#FDE047", "#0F172A"];

    public static TheoryData<string, bool> BrandsAndModes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var brand in Brands)
        {
            data.Add(brand, false);
            data.Add(brand, true);
        }

        return data;
    }

    // Text pairs need 4.5:1 (WCAG 1.4.3); control borders, icons and the focus ring need 3:1 (1.4.11).
    [Theory]
    [MemberData(nameof(BrandsAndModes))]
    public void Every_text_token_pair_has_a_contrast_of_4_5_to_1(string brand, bool dark)
    {
        var t = Tokens(brand, dark);
        var surfaces = new[] { "background", "background-gray", "surface", "readonly" };
        var failures = new List<string>();

        foreach (var text in new[] { "text", "text-secondary" })
        {
            foreach (var surface in surfaces)
            {
                Check(failures, t, text, surface, 4.5);
            }
        }

        // The brand colour is text (links, active nav item) on the page and card surfaces, not on a read-only field.
        foreach (var surface in new[] { "background", "background-gray", "surface" })
        {
            Check(failures, t, "primary", surface, 4.5);
        }

        Check(failures, t, "on-primary", "primary", 4.5);
        Check(failures, t, "on-primary", "primary-hover", 4.5);
        Check(failures, t, "error", "error-background", 4.5);
        Check(failures, t, "error", "surface", 4.5);
        Check(failures, t, "notice", "notice-background", 4.5);
        Check(failures, t, "notice", "surface", 4.5);
        Check(failures, t, "inverse-text", "inverse-background", 4.5);

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [MemberData(nameof(BrandsAndModes))]
    public void Every_border_and_icon_token_pair_has_a_contrast_of_3_to_1(string brand, bool dark)
    {
        var t = Tokens(brand, dark);
        var failures = new List<string>();

        foreach (var surface in new[] { "background", "surface", "readonly" })
        {
            Check(failures, t, "border", surface, 3);
            Check(failures, t, "border-hover", surface, 3);
            Check(failures, t, "primary", surface, 3);
        }

        foreach (var surface in new[] { "background", "surface" })
        {
            Check(failures, t, "icon", surface, 3);
            Check(failures, t, "danger", surface, 3);
            Check(failures, t, "success", surface, 3);
            Check(failures, t, "warning", surface, 3);
            Check(failures, t, "info", surface, 3);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // A status chip is its tone at 14% over the surface (adminkit.css, .adminkit-status-chip); its text is the normal text colour.
    [Theory]
    [MemberData(nameof(BrandsAndModes))]
    public void Every_status_chip_tint_has_a_text_contrast_of_4_5_to_1(string brand, bool dark)
    {
        var t = Tokens(brand, dark);
        var failures = new List<string>();

        foreach (var tone in new[] { "success", "warning", "danger", "icon" })
        {
            var tint = Tint(t[tone], t["surface"], 0.14);
            var contrast = AdminTheme.Contrast(t["text"], tint);
            if (contrast < 4.5)
            {
                failures.Add($"text {t["text"]} on {tone} 14% tint {tint}: {contrast:0.00} < 4.5");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // The same mix as color-mix(in srgb, tone 14%, surface), for opaque #RRGGBB colours.
    private static string Tint(string tone, string surface, double amount)
    {
        string Mix(int start)
        {
            var channel = (int)Math.Round((Convert.ToInt32(tone.Substring(start, 2), 16) * amount) + (Convert.ToInt32(surface.Substring(start, 2), 16) * (1 - amount)));
            return channel.ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
        }

        return "#" + Mix(1) + Mix(3) + Mix(5);
    }

    [Fact]
    public void Light_and_dark_define_the_same_token_names()
    {
        var theme = new AdminTheme(null);

        Assert.Equal(theme.LightTokens.Select(t => t.Key), theme.DarkTokens.Select(t => t.Key));
    }

    [Fact]
    public void The_stylesheet_has_no_colour_literal_and_uses_only_defined_tokens()
    {
        var css = Regex.Replace(File.ReadAllText(StylesheetPath()), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        var theme = new AdminTheme(null);
        var defined = theme.Common.Concat(theme.LightTokens).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        defined.UnionWith(Regex.Matches(css, @"(--adminkit-[a-z0-9-]+)\s*:").Select(m => m.Groups[1].Value));

        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", css);
        Assert.DoesNotContain("rgba(", css, StringComparison.Ordinal);
        Assert.DoesNotContain("--mud-palette", css, StringComparison.Ordinal);

        var undefined = Regex.Matches(css, @"var\((--adminkit-[a-z0-9-]+)").Select(m => m.Groups[1].Value).Where(n => !defined.Contains(n)).Distinct().ToList();
        Assert.True(undefined.Count == 0, "Undefined tokens: " + string.Join(", ", undefined));
    }

    [Fact]
    public void The_stylesheet_uses_only_the_radius_and_font_size_scales()
    {
        var css = Regex.Replace(File.ReadAllText(StylesheetPath()), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        Assert.DoesNotMatch(@"border-radius:\s*[0-9.]+(px|rem)", css);
        Assert.DoesNotMatch(@"font-size:\s*[0-9.]+(px|rem)", css);
    }

    private static Dictionary<string, string> Tokens(string brand, bool dark)
    {
        var theme = new AdminTheme(brand);
        return (dark ? theme.DarkTokens : theme.LightTokens).ToDictionary(t => t.Key.Replace("--adminkit-", string.Empty, StringComparison.Ordinal), t => t.Value);
    }

    private static void Check(List<string> failures, Dictionary<string, string> tokens, string foreground, string background, double ratio)
    {
        var contrast = AdminTheme.Contrast(tokens[foreground], tokens[background]);
        if (contrast < ratio)
        {
            failures.Add($"{foreground} {tokens[foreground]} on {background} {tokens[background]}: {contrast:0.00} < {ratio}");
        }
    }

    private static string StylesheetPath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "AdminKit", "wwwroot", "adminkit.css")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!, "src", "AdminKit", "wwwroot", "adminkit.css");
    }

    [Fact]
    public void The_disabled_button_has_a_plain_line_and_needs_no_important()
    {
        var css = Regex.Replace(File.ReadAllText(StylesheetPath()), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        Assert.DoesNotContain("!important", css, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\.adminkit-button:disabled[^{]*\{[^}]*dashed", css);
        Assert.Matches(@"\.adminkit-button:disabled[^{]*\{[^}]*cursor:\s*not-allowed", css);
    }

    [Fact]
    public void A_raw_disabled_mud_button_gets_the_same_muted_look()
    {
        var css = Regex.Replace(File.ReadAllText(StylesheetPath()), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

        // The raw rule has no kit class in its selector, so it matches a MudButton that is not an AdminButton.
        var rule = Regex.Match(css, @"\.adminkit-shell \.mud-button-root:disabled[^{]*\{([^}]*)\}");
        Assert.True(rule.Success, "No raw disabled MudButton rule.");
        Assert.Matches(@"background-color:\s*var\(--adminkit-disabled-background\)", rule.Groups[1].Value);
        Assert.Matches(@"cursor:\s*not-allowed", rule.Groups[1].Value);
        Assert.DoesNotMatch("dashed", rule.Groups[1].Value);
    }
}
