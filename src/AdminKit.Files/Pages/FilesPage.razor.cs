using System.Globalization;
using AdminKit.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace AdminKit.Files.Pages;

/// <summary>The code of the Files page. Not a contract (the router needs a public type).</summary>
public sealed partial class FilesPage
{
    private const string ModulePath = "./_content/AdminKit.Files/files.js";

    private readonly CancellationTokenSource _disposed = new();
    private static readonly IReadOnlyList<int> PageSizes = [25];
    private readonly List<UploadRow> _rows = [];
    private IJSObjectReference? _module;
    private CancellationTokenSource? _batch;
    private AdminFilePath? _folder;
    private string? _loadedKey;
    private string? _error;
    private string? _folderError;
    private string? _message;
    private string? _copyField;
    private string _folderName = string.Empty;
    private readonly Dictionary<string, int> _skippedByPage = [];
    private int _skipped;
    private AdminFileInput? _picker;
    private IReadOnlyList<AdminFileRejection> _rejected = [];
    private bool _loadFailed;
    private bool _empty;
    private int _tableKey;
    private bool _canRetry;
    private bool _canUpload;
    private bool _canDelete;
    private bool _newFolder;
    private bool _creating;
    private bool _uploading;
    private bool _selectField;
    private FileItem? _preview;

    /// <summary>The folder to show (query value <c>folder</c>); empty for the root.</summary>
    [Parameter]
    [SupplyParameterFromQuery(Name = "folder")]
    public string? FolderQuery { get; set; }

    /// <inheritdoc/>
    protected override async Task OnParametersSetAsync()
    {
        var key = FolderQuery ?? string.Empty;
        if (key == _loadedKey)
        {
            return;
        }

        _loadedKey = key;
        _folder = null;
        _preview = null;
        _error = null;
        _folderError = null;
        var invalid = false;
        if (key.Length > 0)
        {
            if (AdminFilePath.TryParse(key, out var parsed))
            {
                _folder = parsed;
            }
            else
            {
                invalid = true;
            }
        }

        _canUpload = await Access.HasPermissionAsync(FilesPermissions.Upload, _disposed.Token);
        _canDelete = await Access.HasPermissionAsync(FilesPermissions.Delete, _disposed.Token);
        await LoadAsync();
        if (invalid)
        {
            _folderError = L["FilesInvalidFolder"];
            _canRetry = false;
        }
    }

    private string? ShownError => _error ?? _folderError;

    /// <inheritdoc/>
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_selectField)
        {
            _selectField = false;
            await (await ModuleAsync()).InvokeVoidAsync("selectField", "adminkit-files-url-field");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _disposed.CancelAsync();
        _batch?.Dispose();
        if (_module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The circuit is gone; nothing to release.
            }
        }

        _disposed.Dispose();
    }

    // The table is made again, so it asks for the first page of the folder.
    private Task LoadAsync()
    {
        _loadFailed = false;
        _error = null;
        _empty = false;
        _skipped = 0;
        _skippedByPage.Clear();
        _tableKey++;
        return Task.CompletedTask;
    }

    private Task RetryAsync() => LoadAsync();

    private async Task<AdminDataPage<FileItem>> LoadPageAsync(AdminDataRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var listing = await Files.ListAsync(_folder, request.Cursor, cancellationToken);
            _skippedByPage[request.Cursor ?? string.Empty] = listing.SkippedCount;
            _skipped = _skippedByPage.Values.Sum();
            _empty = request.Cursor is null && listing.Items.Count == 0;
            await InvokeAsync(StateHasChanged);
            return new AdminDataPage<FileItem>
            {
                Items = listing.Items,
                HasNext = listing.Continuation is not null,
                NextCursor = listing.Continuation,
            };
        }
        catch (FilesException e)
        {
            _error = ErrorText(e.Error);
            _canRetry = e.Error is FilesError.Unavailable;
        }
        catch (AdminForbiddenException)
        {
            await DeniedAsync();
        }

        _loadFailed = true;
        await InvokeAsync(StateHasChanged);
        return new AdminDataPage<FileItem>();
    }

    // A permission can be removed while the page is open. Show the text, and read the permissions again.
    private async Task DeniedAsync()
    {
        _error = ErrorText(FilesError.Forbidden);
        _canRetry = false;
        _preview = null;
        _canUpload = await Access.HasPermissionAsync(FilesPermissions.Upload, _disposed.Token);
        _canDelete = await Access.HasPermissionAsync(FilesPermissions.Delete, _disposed.Token);
    }

    private async Task CreateFolderAsync()
    {
        if (_creating)
        {
            return;
        }

        _creating = true;
        try
        {
            await Files.CreateFolderAsync(_folder, _folderName, _disposed.Token);
            _newFolder = false;
            _folderName = string.Empty;
            await LoadAsync();
        }
        catch (FilesException e)
        {
            _error = ErrorText(e.Error);
            _canRetry = false;
        }
        catch (AdminForbiddenException)
        {
            await DeniedAsync();
        }
        finally
        {
            _creating = false;
        }
    }

    private async Task AskDeleteAsync(FileItem item)
    {
        var text = item.Url is null
            ? item.Entry.Path.Value
            : $"{item.Entry.Path.Value} {item.Url} {L["FilesDeleteText"]}";
        var title = item.Entry.IsFolder ? L["FilesDeleteFolderTitle"] : L["FilesDeleteTitle"];
        if (await Confirm.ConfirmAsync(title, text, L["FilesDelete"], destructive: true))
        {
            await DeleteAsync(item);
        }
    }

    private async Task DeleteAsync(FileItem doomed)
    {
        try
        {
            if (doomed.Entry.IsFolder)
            {
                var outcome = await Files.DeleteFolderAsync(doomed.Entry.Path, _disposed.Token);
                if (outcome == AdminFileFolderDeleteOutcome.NotEmpty)
                {
                    _error = ErrorText(FilesError.NotEmpty);
                    _canRetry = false;
                    return;
                }

                Navigation.NavigateTo(FolderHref(doomed.Entry.Path.Parent));
                return;
            }

            var deleted = await Files.DeleteFileAsync(doomed.Entry, _disposed.Token);
            await LoadAsync();
            if (!deleted)
            {
                _error = ErrorText(FilesError.NotFound);
                _canRetry = false;
            }
        }
        catch (FilesException e)
        {
            _error = ErrorText(e.Error);
            _canRetry = false;
        }
        catch (AdminForbiddenException)
        {
            await DeniedAsync();
        }
    }

    private void OnRejected(IReadOnlyList<AdminFileRejection> rejected) => _rejected = rejected;

    private async Task OnFilesAsync(IReadOnlyList<AdminSelectedFile> accepted)
    {
        var rejected = _rejected;
        _rejected = [];
        if (_uploading)
        {
            return;
        }

        _error = null;
        _rows.Clear();
        foreach (var item in rejected)
        {
            _rows.Add(new UploadRow(item.Name)
            {
                Status = UploadStatus.Failed,
                Failure = item.Reason switch
                {
                    AdminFileRejectionReason.TooLarge => FilesError.TooLarge,
                    AdminFileRejectionReason.WrongType => FilesError.TypeNotAllowed,
                    _ => null,
                },
                TooMany = item.Reason == AdminFileRejectionReason.TooMany,
            });
        }

        foreach (var file in accepted)
        {
            _rows.Add(new UploadRow(file.Name) { File = file });
        }

        _uploading = true;
        _batch = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
        try
        {
            foreach (var row in _rows.Where(r => r.File is not null))
            {
                await UploadRowAsync(row, _batch.Token);
            }
        }
        finally
        {
            _uploading = false;
            _picker?.Reset();
            _batch.Dispose();
            _batch = null;
        }

        await LoadAsync();
    }

    private async Task UploadRowAsync(UploadRow row, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            row.Status = UploadStatus.Canceled;
            return;
        }

        row.Status = UploadStatus.Uploading;
        var size = Math.Max(row.File!.Size, 1);
        var progress = new SyncProgress(read =>
        {
            var percent = (int)Math.Min(100, read * 100 / size);
            if (percent != row.Percent)
            {
                row.Percent = percent;
                // The service reads off the render thread, so the render goes through the dispatcher.
                _ = InvokeAsync(StateHasChanged);
            }
        });
        try
        {
            var result = await Files.UploadAsync(_folder, row.Name, () => Open(row.File, cancellationToken), progress, cancellationToken);
            row.Status = UploadStatus.Saved;
            row.SavedName = result.Path.Name;
            row.Url = result.Url;
        }
        catch (FilesException e)
        {
            row.Status = UploadStatus.Failed;
            row.Failure = e.Error;
        }
        catch (OperationCanceledException)
        {
            row.Status = UploadStatus.Canceled;
        }
        catch (AdminForbiddenException)
        {
            row.Status = UploadStatus.Failed;
            row.Failure = FilesError.Forbidden;
        }

        StateHasChanged();
    }

    // The kit opens a file in a task that is already complete (Blazor opens the stream at once), and the
    // service takes a synchronous opener, so this wait never blocks.
    private static Stream Open(AdminSelectedFile file, CancellationToken cancellationToken) => file.OpenAsync(cancellationToken).GetAwaiter().GetResult();

    private void CancelUploads() => _batch?.Cancel();

    private static AdminStatusTone StatusTone(UploadRow row) => row.Status switch
    {
        UploadStatus.Saved => AdminStatusTone.Success,
        UploadStatus.Failed => AdminStatusTone.Error,
        UploadStatus.Canceled => AdminStatusTone.Warning,
        _ => AdminStatusTone.Neutral,
    };

    private void ClearRows() => _rows.Clear();

    private async Task CopyAsync(string url)
    {
        _copyField = null;
        var ok = await (await ModuleAsync()).InvokeAsync<bool>("copyText", url);
        if (ok)
        {
            _message = L["FilesUrlCopied"];
        }
        else
        {
            _copyField = url;
            _selectField = true;
        }
    }

    private async Task<IJSObjectReference> ModuleAsync() => _module ??= await JS.InvokeAsync<IJSObjectReference>("import", ModulePath);

    private string FolderHref(AdminFilePath? folder) => Navigation.GetUriWithQueryParameter("folder", folder?.Value);

    private IEnumerable<(string Name, AdminFilePath Path)> Crumbs()
    {
        if (_folder is not { } folder)
        {
            yield break;
        }

        var current = string.Empty;
        foreach (var segment in folder.Segments)
        {
            current = current.Length == 0 ? segment : $"{current}/{segment}";
            yield return (segment, AdminFilePath.Parse(current));
        }
    }

    private static bool IsImage(AdminFileEntry entry) =>
        ContentTypeRules.ForExtension(Path.GetExtension(entry.Path.Name).TrimStart('.'))?.IsImage == true;

    private string AcceptList() => string.Join(',', Files.Settings.AllowedRules.SelectMany(r => r.Extensions.Select(e => "." + e)));

    private string AllowedList() => string.Join(", ", Files.Settings.AllowedRules.Select(r => r.Extensions[0]));

    private static string ModifiedText(FileItem item) =>
        item.Entry.LastModified is { } time ? time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) : string.Empty;

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.CurrentCulture) + " B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        _ => (bytes / (1024d * 1024d)).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
    };

    private string StatusText(UploadRow row) => row.Status switch
    {
        UploadStatus.Failed when row.TooMany => L["FilesErrTooMany"],
        UploadStatus.Queued => L["FilesQueued"],
        UploadStatus.Uploading => L["FilesUploadingPercent", row.Percent],
        UploadStatus.Saved => L["FilesSavedAs", row.SavedName ?? string.Empty],
        UploadStatus.Canceled => L["FilesCanceled"],
        _ => ErrorText(row.Failure ?? FilesError.Unavailable),
    };

    private string ErrorText(FilesError error) => error switch
    {
        FilesError.TooLarge => L["FilesErrTooLarge", FormatSize(Files.Settings.MaxFileSize)],
        FilesError.TypeNotAllowed => L["FilesErrType"],
        FilesError.ContentMismatch => L["FilesErrMismatch"],
        FilesError.NameNotUsable => L["FilesErrName"],
        FilesError.UploadInterrupted => L["FilesErrInterrupted"],
        FilesError.NameTaken => L["FilesErrNameTaken"],
        FilesError.NotFound => L["FilesErrNotFound"],
        FilesError.NotEmpty => L["FilesErrNotEmpty"],
        FilesError.AccessDenied => L["FilesErrAccess"],
        FilesError.Forbidden => L["FilesForbidden"],
        FilesError.Invalid => L["FilesErrInvalid"],
        _ => L["FilesErrUnavailable"],
    };

    private enum UploadStatus
    {
        Queued,
        Uploading,
        Saved,
        Failed,
        Canceled,
    }

    private sealed class UploadRow(string name)
    {
        public string Name { get; } = name;

        public AdminSelectedFile? File { get; init; }

        public UploadStatus Status { get; set; } = UploadStatus.Queued;

        public int Percent { get; set; }

        public string? SavedName { get; set; }

        public string? Url { get; set; }

        public FilesError? Failure { get; set; }

        public bool TooMany { get; init; }
    }

    private sealed class SyncProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }
}
