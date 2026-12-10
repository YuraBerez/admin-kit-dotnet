namespace AdminKit.Files.Tests;

public sealed class AdminFilePathTests
{
    private static readonly string[] PathSegments = ["images", "2026", "logo.png"];

    [Theory]
    [InlineData("a")]
    [InlineData("images/2026/logo.png")]
    [InlineData("a-b_c.d/e.txt")]
    [InlineData("a/b/c/d/e/f/g/h")]
    public void A_canonical_path_is_accepted(string text)
    {
        Assert.True(AdminFilePath.TryParse(text, out var path));
        Assert.Equal(text, path.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/a")]
    [InlineData("a/")]
    [InlineData("a//b")]
    [InlineData("..")]
    [InlineData("../etc/passwd")]
    [InlineData("a/../b")]
    [InlineData("a/./b")]
    [InlineData("a\\b")]
    [InlineData("..\\a")]
    [InlineData("%2e%2e/a")]
    [InlineData("a%2fb")]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    [InlineData("C:/a")]
    [InlineData("c:a")]
    [InlineData("//server/share/a")]
    [InlineData("A")]
    [InlineData("a b")]
    [InlineData(".hidden")]
    [InlineData("a/.folder")]
    [InlineData("a.")]
    [InlineData("con")]
    [InlineData("a/nul.txt")]
    [InlineData("com1.png")]
    [InlineData("é")]
    [InlineData("a\u202Eb")]
    [InlineData("a/b/c/d/e/f/g/h/i")]
    public void A_path_that_is_not_canonical_is_refused(string text) =>
        Assert.False(AdminFilePath.TryParse(text, out _));

    [Fact]
    public void A_long_segment_or_path_is_refused()
    {
        Assert.True(AdminFilePath.TryParse(new string('a', 100), out _));
        Assert.False(AdminFilePath.TryParse(new string('a', 101), out _));
        Assert.False(AdminFilePath.TryParse(string.Join('/', Enumerable.Repeat(new string('a', 60), 7)), out _));
    }

    [Fact]
    public void Parent_name_and_combine_work()
    {
        var path = AdminFilePath.Parse("images/2026/logo.png");

        Assert.Equal("logo.png", path.Name);
        Assert.Equal("images/2026", path.Parent!.Value.Value);
        Assert.Null(AdminFilePath.Parse("a").Parent);
        Assert.Equal("images/x.png", AdminFilePath.Parse("images").Combine("x.png").Value);
        Assert.Equal(PathSegments, path.Segments);
        Assert.True(default(AdminFilePath).IsEmpty);
        Assert.Equal(AdminFilePath.Parse("a/b"), AdminFilePath.Parse("a/b"));
        Assert.Throws<ArgumentException>(() => AdminFilePath.Parse("../a"));
    }
}
