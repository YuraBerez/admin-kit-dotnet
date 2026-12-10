namespace AdminKit.Files.Tests;

public sealed class FilesServiceTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "adminkit-files-svc-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly RecordingAudit _audit = new();

    public FilesServiceTests() => Directory.CreateDirectory(_temp);

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private FilesService Service(FakeAccess? access = null, Action<AdminFilesOptions>? configure = null) =>
        Samples.Service(_store, _audit, access ?? new FakeAccess(FilesPermissions.View, FilesPermissions.Upload, FilesPermissions.Delete), Samples.Settings(o =>
        {
            o.TempDirectory = _temp;
            configure?.Invoke(o);
        }));

    private static Func<Stream> Open(byte[] bytes) => () => new MemoryStream(bytes);

    private int TempFiles => Directory.GetFiles(_temp).Length;

    [Fact]
    public async Task An_upload_is_stored_with_a_normalized_name_the_table_type_and_the_cache_header()
    {
        var result = await Service().UploadAsync(AdminFilePath.Parse("images"), "My Photo (1).PNG", Open(Samples.Png), null, default);

        Assert.Equal("images/my-photo-1.png", result.Path.Value);
        Assert.Equal("https://cdn.example.com/files/images/my-photo-1.png", result.Url);
        Assert.Equal("image/png", result.ContentType);
        var (bytes, request) = _store.Files["images/my-photo-1.png"];
        Assert.Equal(Samples.Png, bytes);
        Assert.Equal("image/png", request.ContentType);
        Assert.Equal("public, max-age=86400", request.CacheControl);
        Assert.Null(request.ContentDisposition);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task A_text_file_is_stored_as_an_attachment()
    {
        await Service().UploadAsync(null, "notes.txt", Open(Samples.Text), null, default);

        var request = _store.Files["notes.txt"].Request;
        Assert.Equal("text/plain; charset=utf-8", request.ContentType);
        Assert.Equal("attachment", request.ContentDisposition);
    }

    [Fact]
    public async Task The_audit_has_an_attempted_and_a_succeeded_entry_with_the_final_path()
    {
        await Service().UploadAsync(null, "logo.png", Open(Samples.Png), null, default);

        Assert.Equal(
            [("files.upload", (string?)null, AdminAuditOutcome.Attempted, (string?)null), ("files.upload", "logo.png", AdminAuditOutcome.Succeeded, null)],
            _audit.Entries);
    }

    [Fact]
    public async Task A_taken_name_gets_a_number_and_the_old_file_stays()
    {
        _store.Files["logo.png"] = ([1], new AdminFilePutRequest(AdminFilePath.Parse("logo.png"), Stream.Null, 1, "image/png", "x", null));

        var result = await Service().UploadAsync(null, "logo.png", Open(Samples.Png), null, default);

        Assert.Equal("logo-2.png", result.Path.Value);
        Assert.Equal([1], _store.Files["logo.png"].Bytes);
    }

    [Fact]
    public async Task When_the_numbers_are_taken_a_random_suffix_is_used()
    {
        for (var i = 1; i <= NameNormalizer.MaxNumberedAttempt; i++)
        {
            var name = NameNormalizer.NormalizeFile("logo.png")!.Value.Candidate(i);
            _store.Files[name] = ([1], new AdminFilePutRequest(AdminFilePath.Parse(name), Stream.Null, 1, "image/png", "x", null));
        }

        var result = await Service().UploadAsync(null, "logo.png", Open(Samples.Png), null, default);

        Assert.Matches("^logo-[0-9a-f]{6}\\.png$", result.Path.Value);
    }

    [Fact]
    public async Task When_no_name_is_free_the_upload_fails_and_is_audited_as_failed()
    {
        var always = new AlwaysTakenStore();
        var service = Samples.Service(always, _audit, new FakeAccess(FilesPermissions.View, FilesPermissions.Upload), Samples.Settings(o => o.TempDirectory = _temp));

        var error = await Assert.ThrowsAsync<FilesException>(() => service.UploadAsync(null, "a.png", Open(Samples.Png), null, default));

        Assert.Equal(FilesError.NameTaken, error.Error);
        Assert.Equal(AdminAuditOutcome.Failed, _audit.Entries[^1].Outcome);
        Assert.Equal("name_taken", _audit.Entries[^1].Reason);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused_by_the_real_byte_count_before_any_write()
    {
        var bytes = new byte[2000];
        Array.Copy(Samples.Png, bytes, Samples.Png.Length);

        var error = await Assert.ThrowsAsync<FilesException>(() => Service(configure: o => o.MaxFileSize = 1000).UploadAsync(null, "big.png", () => new LyingLengthStream(bytes), null, default));

        Assert.Equal(FilesError.TooLarge, error.Error);
        Assert.Equal(0, _store.PutCalls);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task A_file_of_exactly_the_limit_is_accepted()
    {
        var bytes = new byte[1000];
        Array.Copy(Samples.Png, bytes, Samples.Png.Length);

        await Service(configure: o => o.MaxFileSize = 1000).UploadAsync(null, "edge.png", Open(bytes), null, default);

        Assert.Equal(1000, _store.Files["edge.png"].Bytes.Length);
    }

    [Fact]
    public async Task A_browser_file_that_is_too_large_to_open_is_too_large()
    {
        var error = await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, "a.png", () => throw new IOException("too large"), null, default));

        Assert.Equal(FilesError.TooLarge, error.Error);
    }

    [Fact]
    public async Task A_read_failure_in_the_middle_is_an_interrupted_upload()
    {
        var error = await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, "a.png", () => new FailingStream(), null, default));

        Assert.Equal(FilesError.UploadInterrupted, error.Error);
        Assert.Equal(0, _store.PutCalls);
        Assert.Equal(0, TempFiles);
    }

    [Theory]
    [InlineData("page.html")]
    [InlineData("vector.svg")]
    [InlineData("run.exe")]
    [InlineData("script.js")]
    [InlineData("noextension")]
    [InlineData("file.png.php")]
    public async Task A_denied_or_unknown_type_is_refused_before_the_bytes_are_read(string name)
    {
        var opened = false;

        var error = await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, name, () =>
        {
            opened = true;
            return new MemoryStream(Samples.Html);
        }, null, default));

        Assert.Equal(FilesError.TypeNotAllowed, error.Error);
        Assert.False(opened);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Html_named_as_a_png_is_refused_and_the_browser_type_is_not_used()
    {
        var error = await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, "photo.png", Open(Samples.Html), null, default));

        Assert.Equal(FilesError.ContentMismatch, error.Error);
        Assert.Equal(0, _store.PutCalls);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task A_type_that_the_host_did_not_allow_is_refused()
    {
        var service = Service(configure: o =>
        {
            o.AllowedContentTypes.Clear();
            o.AllowedContentTypes.Add("image/png");
        });

        var error = await Assert.ThrowsAsync<FilesException>(() => service.UploadAsync(null, "a.jpg", Open(Samples.Jpeg), null, default));

        Assert.Equal(FilesError.TypeNotAllowed, error.Error);
    }

    [Fact]
    public async Task Zip_is_refused_by_default_and_works_when_allowed()
    {
        await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, "a.zip", Open(Samples.Zip), null, default));

        await Service(configure: o => o.AllowedContentTypes.Add("application/zip")).UploadAsync(null, "a.zip", Open(Samples.Zip), null, default);

        Assert.Equal("attachment", _store.Files["a.zip"].Request.ContentDisposition);
    }

    [Fact]
    public async Task A_traversal_name_is_stored_inside_the_folder_under_a_safe_name()
    {
        var result = await Service().UploadAsync(AdminFilePath.Parse("images"), "../../etc/passwd.txt", Open(Samples.Text), null, default);

        Assert.Equal("images/passwd.txt", result.Path.Value);
    }

    [Fact]
    public async Task A_cancel_in_the_middle_stops_the_upload_and_removes_the_temp_file()
    {
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().UploadAsync(null, "a.png", () => new CancelingStream(Samples.Png, cancel), null, cancel.Token));

        Assert.Equal(0, _store.PutCalls);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task A_store_failure_is_mapped_and_audited_as_failed_and_the_temp_file_is_removed()
    {
        _store.Fail = new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "down");

        var error = await Assert.ThrowsAsync<FilesException>(() => Service().UploadAsync(null, "a.png", Open(Samples.Png), null, default));

        Assert.Equal(FilesError.Unavailable, error.Error);
        Assert.Equal(AdminAuditOutcome.Failed, _audit.Entries[^1].Outcome);
        Assert.Equal(0, TempFiles);
    }

    [Theory]
    [InlineData(AdminFileStoreErrorKind.AccessDenied, "AccessDenied")]
    [InlineData(AdminFileStoreErrorKind.NotFound, "NotFound")]
    [InlineData(AdminFileStoreErrorKind.Invalid, "Invalid")]
    [InlineData(AdminFileStoreErrorKind.Unavailable, "Unavailable")]
    public async Task A_store_error_kind_maps_to_a_files_error(AdminFileStoreErrorKind kind, string expected)
    {
        _store.Fail = new AdminFileStoreException(kind, "x");

        var error = await Assert.ThrowsAsync<FilesException>(() => Service().ListAsync(null, null, default));

        Assert.Equal(Enum.Parse<FilesError>(expected), error.Error);
    }

    [Fact]
    public async Task Progress_reports_the_bytes_read()
    {
        var reported = new List<long>();

        await Service().UploadAsync(null, "a.png", Open(Samples.Png), new Progress<long>(reported.Add), default);
        await Task.Delay(50);

        Assert.Equal(Samples.Png.Length, reported.Max());
    }

    [Fact]
    public async Task The_list_maps_urls_and_thumbnails_and_hides_nothing_about_folders()
    {
        await Service().UploadAsync(null, "small.png", Open(Samples.Png), null, default);
        await Service().UploadAsync(null, "doc.pdf", Open(Samples.Pdf), null, default);
        await _store.CreateFolderAsync(AdminFilePath.Parse("dir"), default);

        var listing = await Service().ListAsync(null, null, default);
        var thin = await Service(configure: o => o.ThumbnailMaxSize = 1).ListAsync(null, null, default);

        Assert.Contains(listing.Items, i => i.Entry.Path.Value == "small.png" && i.ShowThumbnail && i.Url == "https://cdn.example.com/files/small.png");
        Assert.Contains(listing.Items, i => i.Entry.Path.Value == "doc.pdf" && !i.ShowThumbnail);
        Assert.Contains(listing.Items, i => i.Entry.IsFolder && i.Url is null && !i.ShowThumbnail);
        Assert.DoesNotContain(thin.Items, i => i.ShowThumbnail);
    }

    [Fact]
    public async Task Create_folder_normalizes_the_name_and_audits_it()
    {
        var path = await Service().CreateFolderAsync(AdminFilePath.Parse("docs"), "New Folder", default);

        Assert.Equal("docs/new-folder", path.Value);
        Assert.Contains("docs/new-folder", _store.Folders);
        Assert.Equal(("files.folder.create", "docs/new-folder", AdminAuditOutcome.Succeeded, (string?)null), _audit.Entries[^1]);
    }

    [Fact]
    public async Task A_folder_that_is_too_deep_is_invalid()
    {
        var deep = AdminFilePath.Parse("a/b/c/d/e/f/g/h");

        var error = await Assert.ThrowsAsync<FilesException>(() => Service().CreateFolderAsync(deep, "x", default));

        Assert.Equal(FilesError.Invalid, error.Error);
    }

    [Fact]
    public async Task Delete_file_removes_it_and_audits_succeeded_and_a_missing_file_is_failed_not_found()
    {
        var service = Service();
        var result = await service.UploadAsync(null, "a.png", Open(Samples.Png), null, default);
        var entry = new AdminFileEntry(result.Path, false, 10, "image/png", null);

        Assert.True(await service.DeleteFileAsync(entry, default));
        Assert.False(await service.DeleteFileAsync(entry, default));

        Assert.Contains(_audit.Entries, e => e is { Action: "files.delete", Outcome: AdminAuditOutcome.Succeeded });
        Assert.Contains(_audit.Entries, e => e is { Action: "files.delete", Outcome: AdminAuditOutcome.Failed, Reason: "not_found" });
    }

    [Fact]
    public async Task Delete_folder_reports_each_outcome_with_a_reason()
    {
        var service = Service();
        await service.CreateFolderAsync(null, "empty", default);
        await service.CreateFolderAsync(null, "full", default);
        await service.UploadAsync(AdminFilePath.Parse("full"), "a.png", Open(Samples.Png), null, default);

        Assert.Equal(AdminFileFolderDeleteOutcome.NotEmpty, await service.DeleteFolderAsync(AdminFilePath.Parse("full"), default));
        Assert.Equal(AdminFileFolderDeleteOutcome.Deleted, await service.DeleteFolderAsync(AdminFilePath.Parse("empty"), default));
        Assert.Equal(AdminFileFolderDeleteOutcome.NotFound, await service.DeleteFolderAsync(AdminFilePath.Parse("empty"), default));

        Assert.Contains(_audit.Entries, e => e is { Action: "files.folder.delete", Reason: "not_empty" });
        Assert.Contains(_audit.Entries, e => e is { Action: "files.folder.delete", Reason: "not_found" });
        Assert.Contains(_audit.Entries, e => e is { Action: "files.folder.delete", Outcome: AdminAuditOutcome.Succeeded });
    }

    [Fact]
    public async Task Delete_file_refuses_a_folder_entry()
    {
        var error = await Assert.ThrowsAsync<FilesException>(() => Service().DeleteFileAsync(new AdminFileEntry(AdminFilePath.Parse("dir"), true, null, null, null), default));

        Assert.Equal(FilesError.Invalid, error.Error);
    }

    [Fact]
    public async Task Every_method_checks_its_permission_before_anything_else()
    {
        var viewOnly = new FakeAccess(FilesPermissions.View);
        var nothing = new FakeAccess();
        var entry = new AdminFileEntry(AdminFilePath.Parse("a.png"), false, 1, "image/png", null);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(nothing).ListAsync(null, null, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(viewOnly).UploadAsync(null, "a.png", () => throw new InvalidOperationException("must not open"), null, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(viewOnly).CreateFolderAsync(null, "x", default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(viewOnly).DeleteFileAsync(entry, default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(viewOnly).DeleteFolderAsync(AdminFilePath.Parse("x"), default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(new FakeAccess(FilesPermissions.Upload)).UploadAsync(null, "a.png", Open(Samples.Png), null, default));

        Assert.Equal(0, _store.PutCalls);
        Assert.Empty(_audit.Entries);
        Assert.Equal(0, TempFiles);
    }

    [Fact]
    public async Task An_upload_permission_does_not_allow_a_delete_and_the_reverse()
    {
        var uploadOnly = new FakeAccess(FilesPermissions.View, FilesPermissions.Upload);
        var deleteOnly = new FakeAccess(FilesPermissions.View, FilesPermissions.Delete);

        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(uploadOnly).DeleteFolderAsync(AdminFilePath.Parse("x"), default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(deleteOnly).CreateFolderAsync(null, "x", default));
        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service(deleteOnly).UploadAsync(null, "a.png", Open(Samples.Png), null, default));
    }

    private sealed class LyingLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        // The browser said 100 bytes; the stream holds more. The pipeline counts what it reads.
        public override long Length => 100;
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection lost");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("connection lost");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancelingStream(byte[] bytes, CancellationTokenSource cancel) : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => bytes.Length;

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_reads++ == 0)
            {
                bytes.CopyTo(buffer);
                await cancel.CancelAsync();
                return bytes.Length;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class AlwaysTakenStore : IAdminFileStore
    {
        public Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken) => Task.FromResult(AdminFilePutOutcome.AlreadyExists);

        public Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
