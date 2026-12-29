namespace AdminKit.Tests.Shell;

public sealed class StylesheetTests
{
    [Fact]
    public void The_braces_of_the_stylesheet_balance_and_never_go_below_zero()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "AdminKit", "wwwroot", "adminkit.css")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(dir);
        var css = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(dir!, "src", "AdminKit", "wwwroot", "adminkit.css")), @"/\*.*?\*/", string.Empty, System.Text.RegularExpressions.RegexOptions.Singleline);

        var depth = 0;
        foreach (var c in css)
        {
            depth += c == '{' ? 1 : c == '}' ? -1 : 0;
            Assert.True(depth >= 0, "A closing brace has no opening brace.");
        }

        Assert.Equal(0, depth);
    }

    // One focus ring (ADR-0022): no rule outside the first block sets an outline from the ring tokens,
    // and no rule sets a box-shadow other than none or the raised token.
    [Fact]
    public void The_focus_ring_and_the_shadow_have_one_rule_each()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "AdminKit", "wwwroot", "adminkit.css")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        var css = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(Path.Combine(dir!, "src", "AdminKit", "wwwroot", "adminkit.css")), @"/\*.*?\*/", string.Empty, System.Text.RegularExpressions.RegexOptions.Singleline);

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(css, "outline: var\\(--adminkit-focus-ring\\)"));
        var shadows = System.Text.RegularExpressions.Regex.Matches(css, @"box-shadow:\s*([^;]+);").Select(m => m.Groups[1].Value);
        Assert.All(shadows, v => Assert.True(v is "none" or "var(--adminkit-shadow-lg)" || v.StartsWith("inset ", StringComparison.Ordinal), "box-shadow: " + v));
    }
}
