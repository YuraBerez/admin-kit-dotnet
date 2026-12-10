namespace AdminKit.Files.Tests;

/// <summary>
/// The contract of <see cref="IAdminFileStore"/>. Each store has a subclass that supplies a fresh,
/// empty store (the local store here; Azure Blob and S3 in their packages).
/// </summary>
public abstract class FileStoreContractTests : IAsyncLifetime
{
    private IAdminFileStore? _store;

    protected IAdminFileStore Store => _store ?? throw new InvalidOperationException("The store is not created.");

    /// <summary>A new empty store.</summary>
    protected abstract Task<IAdminFileStore> CreateStoreAsync();

    /// <summary>Writes a key that <see cref="AdminFilePath"/> does not accept, straight to the storage.</summary>
    protected abstract Task PutForeignAsync(string key);

    /// <summary>Reads the stored bytes, or null when there is no such file.</summary>
    protected abstract Task<byte[]?> ReadAsync(AdminFilePath path);

    public async Task InitializeAsync() => _store = await CreateStoreAsync();

    public virtual Task DisposeAsync() => Task.CompletedTask;

    protected static AdminFilePutRequest Request(string path, byte[]? bytes = null)
    {
        bytes ??= Samples.Png;
        return new AdminFilePutRequest(AdminFilePath.Parse(path), new MemoryStream(bytes), bytes.Length, "image/png", "public, max-age=60", null);
    }

    [Fact]
    public async Task Put_creates_a_file_that_the_listing_shows_with_its_size()
    {
        Assert.Equal(AdminFilePutOutcome.Created, await Store.PutAsync(Request("images/logo.png"), default));

        var root = await Store.ListAsync(null, null, 50, default);
        var folder = await Store.ListAsync(AdminFilePath.Parse("images"), null, 50, default);

        var images = Assert.Single(root.Entries);
        Assert.True(images.IsFolder);
        Assert.Equal("images", images.Path.Value);
        var file = Assert.Single(folder.Entries);
        Assert.False(file.IsFolder);
        Assert.Equal("images/logo.png", file.Path.Value);
        Assert.Equal(Samples.Png.Length, file.Size);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal(Samples.Png, await ReadAsync(file.Path));
    }

    [Fact]
    public async Task Put_never_overwrites()
    {
        await Store.PutAsync(Request("a.png", Samples.Png), default);

        var second = await Store.PutAsync(Request("a.png", Samples.Jpeg), default);

        Assert.Equal(AdminFilePutOutcome.AlreadyExists, second);
        Assert.Equal(Samples.Png, await ReadAsync(AdminFilePath.Parse("a.png")));
    }

    [Fact]
    public async Task Put_reads_the_stream_from_the_start()
    {
        var stream = new MemoryStream(Samples.Png) { Position = 5 };

        await Store.PutAsync(new AdminFilePutRequest(AdminFilePath.Parse("a.png"), stream, Samples.Png.Length, "image/png", "public", null), default);

        Assert.Equal(Samples.Png, await ReadAsync(AdminFilePath.Parse("a.png")));
    }

    [Fact]
    public async Task Parallel_puts_of_one_path_give_exactly_one_winner_with_its_own_bytes()
    {
        for (var round = 0; round < 25; round++)
        {
            var path = $"race/file-{round}.png";
            var tasks = Enumerable.Range(0, 16).Select(i => Task.Run(() =>
            {
                var bytes = Enumerable.Repeat((byte)i, 64).ToArray();
                return Store.PutAsync(Request(path, bytes), default);
            })).ToList();

            var outcomes = await Task.WhenAll(tasks);

            Assert.Equal(1, outcomes.Count(o => o == AdminFilePutOutcome.Created));
            Assert.Equal(15, outcomes.Count(o => o == AdminFilePutOutcome.AlreadyExists));
            var stored = await ReadAsync(AdminFilePath.Parse(path));
            Assert.NotNull(stored);
            Assert.Equal(64, stored.Length);
            Assert.Single(stored.Distinct());
        }
    }

    [Fact]
    public async Task The_listing_shows_folders_first_then_files_by_name_and_isolates_prefixes()
    {
        await Store.PutAsync(Request("b.png"), default);
        await Store.PutAsync(Request("a.png"), default);
        await Store.CreateFolderAsync(AdminFilePath.Parse("zeta"), default);
        await Store.PutAsync(Request("alpha/in.png"), default);
        await Store.PutAsync(Request("alphabet/other.png"), default);

        var root = await Store.ListAsync(null, null, 50, default);
        var alpha = await Store.ListAsync(AdminFilePath.Parse("alpha"), null, 50, default);

        Assert.Equal(["alpha", "alphabet", "zeta", "a.png", "b.png"], root.Entries.Select(e => e.Path.Value));
        Assert.Equal(["alpha/in.png"], alpha.Entries.Select(e => e.Path.Value));
    }

    [Fact]
    public async Task A_continuation_token_pages_without_gaps_or_repeats()
    {
        foreach (var name in new[] { "f1", "f2" })
        {
            await Store.CreateFolderAsync(AdminFilePath.Parse(name), default);
        }

        foreach (var name in new[] { "a.png", "b.png", "c.png", "d.png", "e.png" })
        {
            await Store.PutAsync(Request(name), default);
        }

        var seen = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await Store.ListAsync(null, token, 3, default);
            seen.AddRange(page.Entries.Select(e => e.Path.Value));
            token = page.Continuation;
            pages++;
        }
        while (token is not null && pages < 10);

        // The order across pages is the order of the storage; no entry is missing or repeated.
        Assert.Equal(["a.png", "b.png", "c.png", "d.png", "e.png", "f1", "f2"], seen.OrderBy(x => x, StringComparer.Ordinal));
        Assert.True(pages >= 2, "The listing must page.");
    }

    [Fact]
    public async Task An_empty_folder_is_listed_and_the_marker_is_not()
    {
        await Store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);
        await Store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);

        var root = await Store.ListAsync(null, null, 50, default);
        var docs = await Store.ListAsync(AdminFilePath.Parse("docs"), null, 50, default);

        Assert.Equal(["docs"], root.Entries.Select(e => e.Path.Value));
        Assert.Empty(docs.Entries);
        Assert.Equal(0, docs.SkippedCount);
    }

    [Fact]
    public async Task Delete_removes_a_file_and_reports_a_missing_one()
    {
        await Store.PutAsync(Request("a.png"), default);

        Assert.True(await Store.DeleteAsync(AdminFilePath.Parse("a.png"), default));
        Assert.False(await Store.DeleteAsync(AdminFilePath.Parse("a.png"), default));
        Assert.Empty((await Store.ListAsync(null, null, 50, default)).Entries);
    }

    [Fact]
    public async Task Delete_folder_works_only_for_an_empty_folder()
    {
        await Store.CreateFolderAsync(AdminFilePath.Parse("empty"), default);
        await Store.PutAsync(Request("full/a.png"), default);

        Assert.Equal(AdminFileFolderDeleteOutcome.Deleted, await Store.DeleteFolderAsync(AdminFilePath.Parse("empty"), default));
        Assert.Equal(AdminFileFolderDeleteOutcome.NotFound, await Store.DeleteFolderAsync(AdminFilePath.Parse("empty"), default));
        Assert.Equal(AdminFileFolderDeleteOutcome.NotEmpty, await Store.DeleteFolderAsync(AdminFilePath.Parse("full"), default));
        Assert.NotNull(await ReadAsync(AdminFilePath.Parse("full/a.png")));
    }

    [Fact]
    public async Task A_folder_stays_after_its_last_file_is_deleted_only_when_it_was_created()
    {
        await Store.CreateFolderAsync(AdminFilePath.Parse("keep"), default);
        await Store.PutAsync(Request("keep/a.png"), default);

        await Store.DeleteAsync(AdminFilePath.Parse("keep/a.png"), default);

        Assert.Equal(["keep"], (await Store.ListAsync(null, null, 50, default)).Entries.Select(e => e.Path.Value));
    }

    [Fact]
    public async Task A_key_that_is_not_a_valid_path_is_skipped_and_counted_and_does_not_break_the_listing()
    {
        await Store.PutAsync(Request("good.png"), default);
        await PutForeignAsync("Bad Name.PNG");
        await PutForeignAsync("UPPER.png");

        var page = await Store.ListAsync(null, null, 50, default);

        Assert.Equal(["good.png"], page.Entries.Select(e => e.Path.Value));
        Assert.Equal(2, page.SkippedCount);
    }

    [Fact]
    public async Task Skipped_keys_are_counted_once_over_all_pages_of_a_listing()
    {
        foreach (var name in new[] { "a.png", "b.png", "c.png" })
        {
            await Store.PutAsync(Request(name), default);
        }

        await PutForeignAsync("Bad One.PNG");
        await PutForeignAsync("Bad Two.PNG");

        var counts = new List<int>();
        var seen = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await Store.ListAsync(null, token, 2, default);
            counts.Add(page.SkippedCount);
            seen.AddRange(page.Entries.Select(e => e.Path.Value));
            token = page.Continuation;
            pages++;
        }
        while (token is not null && pages < 10);

        Assert.Equal(["a.png", "b.png", "c.png"], seen.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(2, counts.Sum());
    }

    [Fact]
    public async Task The_default_path_is_refused()
    {
        var error = await Assert.ThrowsAsync<AdminFileStoreException>(() => Store.DeleteAsync(default, default));

        Assert.Equal(AdminFileStoreErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_canceled_call_throws_the_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.ListAsync(null, null, 10, cancel.Token));
    }
}
