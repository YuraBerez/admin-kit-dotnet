using System.Diagnostics;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace AdminKit.Components;

/// <summary>
/// A server-paged table. The host gives one <see cref="Load"/> callback; the table asks for one page at
/// a time (never more than <see cref="MaxPageSize"/> rows), cancels a request that a newer one replaces,
/// drops the result of an older request (the last request wins) and does nothing after it is disposed.
/// </summary>
/// <typeparam name="TItem">The row type.</typeparam>
public sealed partial class AdminDataTable<TItem> : ComponentBase, IDisposable
{
    /// <summary>The most rows in one page.</summary>
    public const int MaxPageSize = 100;

    /// <summary>The longest search text.</summary>
    public const int MaxSearchLength = 200;

    internal static readonly TimeSpan DefaultSearchDelay = TimeSpan.FromMilliseconds(300);

    private readonly List<AdminColumn<TItem>> _columns = [];
    private readonly List<string?> _cursors = [null];
    private AdminDataPage<TItem>? _data;
    private CancellationTokenSource? _cts;
    private ITimer? _timer;
    private AdminActorDirectory? _directory;
    private ILogger? _logger;
    private TimeSpan _searchDelay = DefaultSearchDelay;
    private TimeProvider _time = TimeProvider.System;
    private int _requestId;
    private int _page = 1;
    private int _pageSize = 25;
    private int _index;
    private int _okPage = 1;
    private int _okIndex;
    private string? _sortKey;
    private bool _descending;
    private string _searchInput = string.Empty;
    private string? _search;
    private string? _error;
    private bool _errorOnCursor;
    private bool _loading;
    private bool _disposed;
    private bool _columnsChanged;
    private bool _started;
    private bool _flushActors;
    private bool _pageSizeSet;
    private bool _busyHeld;
    private bool _columnsDirty;
    private int _failedPage;
    private RenderFragment? _lastColumns;
    private IReadOnlyList<int> _pageSizes = [25, 50, 100];

    /// <summary>
    /// The callback that gives one page. It gets the request (page, size, sort, search, cursor) and a token that
    /// the table cancels when a newer request replaces this one or the table goes away. A host that throws
    /// shows the error state with "Try again"; do not put secrets in the exception, it is only logged.
    /// </summary>
    [Parameter, EditorRequired]
    public Func<AdminDataRequest, CancellationToken, Task<AdminDataPage<TItem>>> Load { get; set; } = default!;

    /// <summary>The columns: <see cref="AdminColumn{TItem}"/> children.</summary>
    [Parameter]
    public RenderFragment? Columns { get; set; }

    /// <summary>A key that is unique for each row, for example the ID. It keeps the rows stable and names the row actions.</summary>
    [Parameter, EditorRequired]
    public Func<TItem, string> RowKey { get; set; } = default!;

    /// <summary>The table name for assistive tools (the caption).</summary>
    [Parameter, EditorRequired]
    public string Caption { get; set; } = string.Empty;

    /// <summary>True to show a search box. The search waits 300 ms after the last key.</summary>
    [Parameter]
    public bool Searchable { get; set; }

    /// <summary>The sizes in the pager. The default is 25, 50 and 100; a size above <see cref="MaxPageSize"/> is not used.</summary>
    [Parameter]
    public IReadOnlyList<int> PageSizes { get; set; } = [25, 50, 100];

    /// <summary>
    /// False to show every row in one list with no pager, for a list that the host holds in memory. The table asks for
    /// one page of <see cref="MaxPageSize"/> rows and shows all the rows that the callback gives, so the callback must
    /// ignore the page size. The default is true.
    /// </summary>
    [Parameter]
    public bool Paged { get; set; } = true;

    /// <summary>The first page size. Without a value the first size of <see cref="PageSizes"/> is used.</summary>
    [Parameter]
    public int? PageSize { get; set; }

    /// <summary>The actions of a row, in the last cell. Give each action a label that names the row, for example "Delete {name}".</summary>
    [Parameter]
    public RenderFragment<TItem>? RowActions { get; set; }

    /// <summary>The text when the table has no rows and no search. Without a value a default text shows.</summary>
    [Parameter]
    public string? EmptyText { get; set; }

    /// <summary>
    /// The row density. <see cref="AdminDataTableDensity.Compact"/> gives denser rows for a long list. The default is
    /// <see cref="AdminDataTableDensity.Comfortable"/>. The card layout of a narrow box does not change.
    /// </summary>
    [Parameter]
    public AdminDataTableDensity Density { get; set; } = AdminDataTableDensity.Comfortable;

    /// <summary>
    /// True to keep the header row at the top while the rows scroll in a box of limited height. The default is false.
    /// In card mode (a box narrower than 480 px) the box has no height limit and the header does not stick: the cards
    /// are one list, and the header is hidden there anyway.
    /// </summary>
    [Parameter]
    public bool StickyHeader { get; set; }

    /// <summary>Extra HTML attributes for the table box. Only <c>aria-*</c> and <c>data-*</c> keys are used.</summary>
    [Parameter(CaptureUnmatchedValues = true)]
    public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    [Inject]
    private IServiceProvider Services { get; set; } = default!;

    private AdminPagerMode Mode => _data is { TotalCount: null } ? AdminPagerMode.Cursor : AdminPagerMode.Offset;

    private string BoxClass => StickyHeader ? "adminkit-datatable-box adminkit-datatable-sticky" : "adminkit-datatable-box";

    private string TableClass => Density == AdminDataTableDensity.Compact ? "adminkit-table adminkit-table-compact" : "adminkit-table";

    private bool HasSearch => !string.IsNullOrWhiteSpace(_search);

    private string StatusText => _data is null || _data.Items.Count == 0
        ? string.Empty
        : Mode == AdminPagerMode.Offset
            ? L["PagerRange", (long)(_page - 1) * _pageSize + 1, (long)(_page - 1) * _pageSize + _data.Items.Count, _data.TotalCount ?? 0]
            : L["PagerRows", _data.Items.Count];

    private IReadOnlyDictionary<string, object>? SafeAttributes => AdditionalAttributes?
        .Where(a => a.Key.StartsWith("aria-", StringComparison.OrdinalIgnoreCase) || a.Key.StartsWith("data-", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Loads the current page again. The old rows stay until the new ones arrive.</summary>
    /// <returns>A task that ends when the load ends.</returns>
    public Task Reload() => LoadAsync();

    internal void ColumnChanged()
    {
        // The columns draw after the table built its rows: one more render shows a new Cell or Title.
        if (_columnsDirty)
        {
            _columnsDirty = false;
            _columnsChanged = true;
        }
    }

    private void BusyBegin()
    {
        if (!_busyHeld && _directory is not null)
        {
            _busyHeld = true;
            _directory.TableBusyBegin();
        }
    }

    private void BusyEnd()
    {
        if (_busyHeld)
        {
            _busyHeld = false;
            _directory?.TableBusyEnd();
        }
    }

    internal void AddColumn(AdminColumn<TItem> column)
    {
        _columns.Add(column);
        _columnsChanged = true;
    }

    internal void RemoveColumn(AdminColumn<TItem> column)
    {
        if (_columns.Remove(column))
        {
            _columnsChanged = true;
        }
    }

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        var timing = Services.GetService(typeof(AdminDataTableTiming)) as AdminDataTableTiming;
        _searchDelay = timing?.SearchDelay ?? DefaultSearchDelay;
        _time = timing?.Time ?? TimeProvider.System;
        _logger = (Services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("AdminKit.DataTable");
        _directory = Services.GetService(typeof(AdminActorDirectory)) as AdminActorDirectory;
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        _pageSizes = [.. (PageSizes ?? []).Where(s => s >= 1 && s <= MaxPageSize).Distinct()];
        if (_pageSizes.Count == 0)
        {
            _pageSizes = [25, 50, 100];
        }

        if (!_pageSizeSet)
        {
            _pageSizeSet = true;
            _pageSize = Paged ? Math.Clamp(PageSize ?? _pageSizes[0], 1, MaxPageSize) : MaxPageSize;
        }

        if (_started && !ReferenceEquals(_lastColumns, Columns))
        {
            _columnsDirty = true;
        }

        _lastColumns = Columns;
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_disposed)
        {
            return;
        }

        // The actor components of the page registered while it rendered; a flag that is set during this method waits for the next render.
        var flush = _flushActors;
        if (_columnsChanged)
        {
            _columnsChanged = false;
            StateHasChanged();
        }

        if (!_started)
        {
            // The first load starts after the first render, so a prerender does not call the host.
            _started = true;
            await LoadAsync().ConfigureAwait(true);
        }

        if (flush && _directory is not null)
        {
            _flushActors = false;
            try
            {
                await _directory.FlushAsync(CancellationToken.None).ConfigureAwait(true);
            }
            finally
            {
                BusyEnd();
            }
        }
    }

    private static string ColumnClass(AdminColumn<TItem> column) =>
        column.Priority == AdminColumnPriority.Low ? "adminkit-col-low" : column.Priority == AdminColumnPriority.High ? "adminkit-col-high" : string.Empty;

    private string? SortOf(AdminColumn<TItem> column) =>
        column.Key is null ? null : column.Key != _sortKey ? "none" : _descending ? "descending" : "ascending";

    private string SortIcon(AdminColumn<TItem> column) =>
        column.Key is null || column.Key != _sortKey ? "↕" : _descending ? "↓" : "↑";

    private AdminDataRequest BuildRequest() => new()
    {
        Page = _page,
        PageSize = _pageSize,
        SortKey = _sortKey,
        Descending = _descending,
        Search = HasSearch ? _search!.Trim() : null,
        Cursor = Mode == AdminPagerMode.Cursor ? _cursors[_index] : null,
    };

    private async Task LoadAsync(bool afterLastPageFix = false)
    {
        if (_disposed)
        {
            return;
        }

        var previous = _cts;
        var cts = new CancellationTokenSource();
        _cts = cts;
        if (previous is not null)
        {
            await previous.CancelAsync().ConfigureAwait(true);
            previous.Dispose();
        }

        var id = ++_requestId;
        var request = BuildRequest();
        BusyBegin();
        _loading = true;
        _error = null;
        StateHasChangedIfAlive();
        try
        {
            var page = await Load(request, cts.Token).ConfigureAwait(true);
            if (_disposed || id != _requestId)
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(page);
            _data = page;
            _okPage = _page;
            _okIndex = _index;
            _errorOnCursor = false;
            _directory?.NewRound();
            _flushActors = true;

            // A delete can leave the page beyond the last one: go back to the last page.
            if (!afterLastPageFix && page is { Items.Count: 0, TotalCount: > 0 } && _page > 1)
            {
                _page = (int)Math.Max(1, (page.TotalCount.Value + _pageSize - 1) / _pageSize);
                _loading = false;
                await LoadAsync(afterLastPageFix: true).ConfigureAwait(true);
                return;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested || id != _requestId || _disposed)
        {
            // A newer request or the end of the table cancelled this one: nothing to show.
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_disposed || id != _requestId)
            {
                return;
            }

            _failedPage = _page;
            _error = Activity.Current?.TraceId.ToString()[..8] ?? Guid.NewGuid().ToString("N")[..8];
            _errorOnCursor = request.Cursor is not null;
            _page = _okPage;
            _index = _okIndex;
            if (_logger is { } logger)
            {
                LogLoadFailed(logger, ex, _error);
            }
        }

        if (id == _requestId)
        {
            _loading = false;
            if (_error is not null)
            {
                BusyEnd();
            }
        }

        StateHasChangedIfAlive();
    }

    private static readonly Action<ILogger, string, Exception?> LogLoadFailedMessage =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(150, "DataTableLoadFailed"), "A data table could not load a page (reference {Reference}).");

    private static void LogLoadFailed(ILogger logger, Exception ex, string reference) => LogLoadFailedMessage(logger, reference, ex);

    private void StateHasChangedIfAlive()
    {
        if (!_disposed)
        {
            _ = InvokeAsync(() =>
            {
                if (!_disposed)
                {
                    StateHasChanged();
                }
            });
        }
    }

    private Task RetryAsync()
    {
        if (_errorOnCursor)
        {
            // A cursor that the host rejected (an expired token) starts again from the first page.
            ResetPaging();
        }
        else if (_failedPage > 0)
        {
            // A failed page change tries the requested page again.
            _page = _failedPage;
        }

        return LoadAsync();
    }

    private void ResetPaging()
    {
        _page = 1;
        _index = 0;
        _okPage = 1;
        _okIndex = 0;
        _cursors.Clear();
        _cursors.Add(null);
    }

    private Task SortAsync(AdminColumn<TItem> column)
    {
        if (column.Key is null)
        {
            return Task.CompletedTask;
        }

        if (column.Key != _sortKey)
        {
            _sortKey = column.Key;
            _descending = false;
        }
        else if (!_descending)
        {
            _descending = true;
        }
        else
        {
            _sortKey = null;
            _descending = false;
        }

        ResetPaging();
        return LoadAsync();
    }

    private Task PageChangedAsync(int page)
    {
        _page = Math.Max(1, page);
        return LoadAsync();
    }

    private Task PageSizeChangedAsync(int size)
    {
        _pageSize = Math.Clamp(size, 1, MaxPageSize);
        ResetPaging();
        return LoadAsync();
    }

    private Task NextAsync()
    {
        if (_data?.NextCursor is not { } cursor)
        {
            return Task.CompletedTask;
        }

        _cursors.RemoveRange(_index + 1, _cursors.Count - _index - 1);
        _cursors.Add(cursor);
        _index++;
        _page = _index + 1;
        return LoadAsync();
    }

    private Task PreviousAsync()
    {
        if (_index == 0)
        {
            return Task.CompletedTask;
        }

        // A cursor of the host wins over the stack.
        if (_data?.PreviousCursor is { } cursor)
        {
            _cursors[_index - 1] = cursor;
        }

        _index--;
        _page = _index + 1;
        return LoadAsync();
    }

    private void SearchTyped(string? text)
    {
        _searchInput = text ?? string.Empty;
        if (_disposed)
        {
            return;
        }

        // One timer: a new key restarts it.
        if (_timer is null)
        {
            _timer = _time.CreateTimer(_ => _ = InvokeAsync(ApplySearchAsync), null, _searchDelay, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _timer.Change(_searchDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private Task ApplySearchAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        var text = _searchInput.Trim();
        if (text.Length > MaxSearchLength)
        {
            text = text[..MaxSearchLength];
        }

        var next = text.Length == 0 ? null : text;
        if (string.Equals(next, _search, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        _search = next;
        ResetPaging();
        return LoadAsync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Dispose();
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by a newer request.
        }

        _cts?.Dispose();
        BusyEnd();
    }
}
