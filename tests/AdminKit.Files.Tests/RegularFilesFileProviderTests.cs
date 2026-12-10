namespace AdminKit.Files.Tests;

public sealed class RegularFilesFileProviderTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "adminkit-files-provider-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _outside;

    public RegularFilesFileProviderTests()
    {
        _root = Path.Combine(_base, "root");
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(Path.Combine(_root, "dir"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_root, "a.txt"), "a");
        File.WriteAllText(Path.Combine(_root, "dir", "b.txt"), "b");
        File.WriteAllText(Path.Combine(_outside, "secret.json"), "{\"key\":\"secret\"}");
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    [Fact]
    public void A_regular_file_is_served()
    {
        using var provider = new RegularFilesFileProvider(_root);

        Assert.True(provider.GetFileInfo("/a.txt").Exists);
        Assert.True(provider.GetFileInfo("/dir/b.txt").Exists);
    }

    [Fact]
    public void A_link_to_a_file_outside_the_root_is_not_found()
    {
        File.CreateSymbolicLink(Path.Combine(_root, "x.json"), Path.Combine(_outside, "secret.json"));

        using var provider = new RegularFilesFileProvider(_root);
        Assert.False(provider.GetFileInfo("/x.json").Exists);
    }

    [Fact]
    public void A_link_to_a_file_inside_the_root_is_not_found_either()
    {
        File.CreateSymbolicLink(Path.Combine(_root, "alias.txt"), Path.Combine(_root, "a.txt"));

        using var provider = new RegularFilesFileProvider(_root);
        Assert.False(provider.GetFileInfo("/alias.txt").Exists);
    }

    [Fact]
    public void A_file_below_a_linked_directory_is_not_found()
    {
        Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), _outside);
        Directory.CreateSymbolicLink(Path.Combine(_root, "dir", "deep"), _outside);
        using var provider = new RegularFilesFileProvider(_root);

        Assert.False(provider.GetFileInfo("/linked/secret.json").Exists);
        Assert.False(provider.GetFileInfo("/dir/deep/secret.json").Exists);
    }

    [Theory]
    [InlineData("/../outside/secret.json")]
    [InlineData("/dir/../../outside/secret.json")]
    [InlineData("/")]
    [InlineData("")]
    [InlineData("/missing.txt")]
    public void A_path_outside_or_empty_is_not_found(string path)
    {
        using var provider = new RegularFilesFileProvider(_root);
        Assert.False(provider.GetFileInfo(path).Exists);
    }

    [Fact]
    public void A_directory_is_never_listed()
    {
        using var provider = new RegularFilesFileProvider(_root);

        Assert.False(provider.GetDirectoryContents("/").Exists);
        Assert.False(provider.GetDirectoryContents("/dir").Exists);
    }

    [Fact]
    public void A_root_that_is_itself_a_link_still_works()
    {
        var linkRoot = Path.Combine(_base, "link-root");
        Directory.CreateSymbolicLink(linkRoot, _root);

        using var provider = new RegularFilesFileProvider(linkRoot);
        Assert.True(provider.GetFileInfo("/a.txt").Exists);
    }
}
