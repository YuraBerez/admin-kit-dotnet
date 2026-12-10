namespace AdminKit.Files.Tests;

public sealed class NameNormalizerTests
{
    private static readonly int[] Attempts = [1, 2, 20, 21, 22];

    [Theory]
    [InlineData("My Photo (1).PNG", "my-photo-1.png")]
    [InlineData("logo.png", "logo.png")]
    [InlineData("a.php.png", "a-php.png")]
    [InlineData("../../etc/passwd.txt", "passwd.txt")]
    [InlineData("..\\..\\a.png", "a.png")]
    [InlineData("C:\\fakepath\\Report Final.PDF", "report-final.pdf")]
    [InlineData("Café Ünïcode.jpg", "cafe-unicode.jpg")]
    [InlineData("Знімок.png", "file.png")]
    [InlineData(".png", "file.png")]
    [InlineData("con.txt", "con-file.txt")]
    [InlineData("--a--.png", "a.png")]
    [InlineData("a\u202Eb.png", "a-b.png")]
    public void A_browser_name_becomes_a_safe_name(string input, string expected)
    {
        var name = NameNormalizer.NormalizeFile(input);

        Assert.NotNull(name);
        Assert.Equal(expected, name.Value.Candidate(1));
        Assert.True(AdminFilePath.IsValidSegment(name.Value.Candidate(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("noextension")]
    [InlineData("trailing.")]
    [InlineData("a.пнг")]
    [InlineData("a.toolongextension")]
    [InlineData("a.p-g")]
    public void A_name_without_a_usable_extension_is_refused(string input) =>
        Assert.Null(NameNormalizer.NormalizeFile(input));

    [Fact]
    public void Candidates_number_then_use_a_random_suffix_and_stay_valid()
    {
        var name = NameNormalizer.NormalizeFile(new string('x', 200) + ".png")!.Value;

        Assert.Equal(NameNormalizer.MaxStemLength + 4, name.Candidate(1).Length);
        Assert.EndsWith("-2.png", name.Candidate(2), StringComparison.Ordinal);
        Assert.EndsWith("-20.png", name.Candidate(20), StringComparison.Ordinal);
        var random = name.Candidate(21);
        Assert.NotEqual(random, name.Candidate(22));
        Assert.All(Attempts, a => Assert.True(AdminFilePath.IsValidSegment(name.Candidate(a))));
    }

    [Theory]
    [InlineData("New Folder", "new-folder")]
    [InlineData("..", "folder")]
    [InlineData("a/../b", "b")]
    [InlineData(".hidden", "hidden")]
    [InlineData("con", "con-file")]
    [InlineData("Документи", "folder")]
    public void A_folder_name_becomes_a_valid_segment(string input, string expected)
    {
        var name = NameNormalizer.NormalizeFolder(input);

        Assert.Equal(expected, name);
        Assert.True(AdminFilePath.IsValidSegment(name));
    }
}
