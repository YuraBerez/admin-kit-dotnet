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
}
