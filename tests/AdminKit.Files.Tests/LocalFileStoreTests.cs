namespace AdminKit.Files.Tests;

public sealed class LocalFileStoreTests : FileStoreContractTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "adminkit-files-test-" + Guid.NewGuid().ToString("N"));

    protected override Task<IAdminFileStore> CreateStoreAsync()
    {
        Directory.CreateDirectory(_root);
        return Task.FromResult<IAdminFileStore>(new LocalFileStore(_root));
    }

    protected override Task PutForeignAsync(string key)
    {
        File.WriteAllBytes(Path.Combine(_root, key), Samples.Png);
        return Task.CompletedTask;
    }

    protected override Task<byte[]?> ReadAsync(AdminFilePath path)
    {
        var full = Path.Combine(_root, path.Value);
        return Task.FromResult(File.Exists(full) ? File.ReadAllBytes(full) : null);
    }

    public override Task DisposeAsync()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task The_local_store_counts_skipped_keys_on_the_last_page_and_keeps_folders_first_over_all_pages()
    {
        await Store.CreateFolderAsync(AdminFilePath.Parse("z"), default);
        foreach (var name in new[] { "a.png", "b.png", "c.png" })
        {
            await Store.PutAsync(Request(name), default);
        }

        await PutForeignAsync("Bad.PNG");

        var first = await Store.ListAsync(null, null, 2, default);
        var last = await Store.ListAsync(null, first.Continuation, 2, default);
        var all = await Store.ListAsync(null, last.Continuation, 2, default);

        Assert.Equal(["z", "a.png"], first.Entries.Select(e => e.Path.Value));
        Assert.Equal(0, first.SkippedCount);
        Assert.Equal(1, last.SkippedCount + all.SkippedCount);
    }

    [Fact]
    public async Task A_write_leaves_no_temp_file_also_after_a_refused_one()
    {
        await Store.PutAsync(Request("a.png"), default);
        await Store.PutAsync(Request("a.png"), default);

        var temp = Path.Combine(_root, ".tmp");
        Assert.True(!Directory.Exists(temp) || Directory.GetFileSystemEntries(temp).Length == 0);
    }

    [Fact]
    public async Task The_temp_folder_is_not_listed_and_not_counted()
    {
        await Store.PutAsync(Request("a.png"), default);

        var page = await Store.ListAsync(null, null, 50, default);

        Assert.Equal(["a.png"], page.Entries.Select(e => e.Path.Value));
        Assert.Equal(0, page.SkippedCount);
    }

    [Fact]
    public async Task Stale_temp_files_are_removed_at_the_first_list()
    {
        var temp = Path.Combine(_root, ".tmp");
        Directory.CreateDirectory(temp);
        var stale = Path.Combine(temp, "old");
        var fresh = Path.Combine(temp, "new");
        await File.WriteAllBytesAsync(stale, [1]);
        await File.WriteAllBytesAsync(fresh, [1]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));

        await Store.ListAsync(null, null, 10, default);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task A_listed_file_has_the_content_type_of_its_extension()
    {
        await File.WriteAllBytesAsync(Path.Combine(_root, "doc.pdf"), Samples.Pdf);

        var page = await Store.ListAsync(null, null, 10, default);

        Assert.Equal("application/pdf", Assert.Single(page.Entries).ContentType);
    }

    [Fact]
    public async Task A_symbolic_link_inside_the_root_is_refused_and_touches_nothing_outside()
    {
        var outside = Path.Combine(Path.GetTempPath(), "adminkit-files-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        await File.WriteAllBytesAsync(Path.Combine(outside, "secret.png"), Samples.Png);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "link"), outside);
            var link = AdminFilePath.Parse("link");

            var list = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.ListAsync(link, null, 10, default));
            var put = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.PutAsync(Request("link/new.png"), default));
            var delete = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.DeleteAsync(AdminFilePath.Parse("link/secret.png"), default));
            var folder = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.CreateFolderAsync(AdminFilePath.Parse("link/sub"), default));

            Assert.All([list, put, delete, folder], e => Assert.Equal(AdminFileStoreErrorKind.Invalid, e.Kind));
            Assert.True(File.Exists(Path.Combine(outside, "secret.png")));
            Assert.False(File.Exists(Path.Combine(outside, "new.png")));
            Assert.False(Directory.Exists(Path.Combine(outside, "sub")));
            var root = await Store.ListAsync(null, null, 10, default);
            Assert.Empty(root.Entries);
            Assert.Equal(1, root.SkippedCount);
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task A_file_in_the_way_of_a_folder_is_refused()
    {
        await Store.PutAsync(Request("name.png"), default);

        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.CreateFolderAsync(AdminFilePath.Parse("name.png"), default));

        Assert.Equal(AdminFileStoreErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_folder_with_a_foreign_entry_is_not_empty()
    {
        await Store.CreateFolderAsync(AdminFilePath.Parse("shared"), default);
        await File.WriteAllBytesAsync(Path.Combine(_root, "shared", "Foreign File"), [1]);

        Assert.Equal(AdminFileFolderDeleteOutcome.NotEmpty, await Store.DeleteFolderAsync(AdminFilePath.Parse("shared"), default));
    }

    [Fact]
    public void The_options_are_checked()
    {
        Assert.NotEmpty(LocalFileStore.Validate(new AdminLocalFilesOptions()));
        Assert.NotEmpty(LocalFileStore.Validate(new AdminLocalFilesOptions { RootDirectory = "relative/path" }));
        Assert.Empty(LocalFileStore.Validate(new AdminLocalFilesOptions { RootDirectory = _root }));
        Assert.True(Directory.Exists(_root));
    }
}
