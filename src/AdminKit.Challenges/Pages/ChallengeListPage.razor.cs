using AdminKit.Components;
using Microsoft.AspNetCore.Components;

namespace AdminKit.Challenges.Pages;

/// <summary>The code of the program list page. Not a contract (the router needs a public type).</summary>
public sealed partial class ChallengeListPage : IDisposable
{
    private readonly CancellationTokenSource _disposed = new();
    private AdminDataTable<ChallengeSummary>? _table;
    private string? _error;
    private string _title = string.Empty;
    private string _key = string.Empty;
    private string _locale = ChallengeValidator.DefaultLocaleName;
    private bool _canManage;
    private bool _creating;
    private bool _busy;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed.Cancel();
        _disposed.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task OnInitializedAsync() => _canManage = await Programs.CanManageAsync(_disposed.Token);

    private static string StatusText(ChallengeSummary program) =>
        program.State == "published" ? $"Published v{program.PublishedVersion}" : program.LastVersion > 0 ? "Draft (unpublished)" : "Draft";

    private static string? DeleteBlockedReason(ChallengeSummary program) =>
        program.LastVersion > 0 || program.State == "published"
            ? "A program that was published keeps its snapshots, so it cannot be deleted. Unpublish it instead."
            : null;

    private static Dictionary<string, object> Attrs(string action, string label, string? describedBy = null)
    {
        var attributes = new Dictionary<string, object> { ["data-action"] = action, ["aria-label"] = label };
        if (describedBy is not null)
        {
            attributes["aria-describedby"] = describedBy;
        }

        return attributes;
    }

    private async Task<AdminDataPage<ChallengeSummary>> LoadAsync(AdminDataRequest request, CancellationToken cancellationToken)
    {
        var all = await Programs.ListAsync(cancellationToken);
        var text = request.Search?.Trim();
        var matches = string.IsNullOrEmpty(text)
            ? all
            : [.. all.Where(q => q.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || q.Key.Contains(text, StringComparison.OrdinalIgnoreCase))];
        var skip = (request.Page - 1) * request.PageSize;
        return new AdminDataPage<ChallengeSummary>
        {
            Items = [.. matches.Skip(skip).Take(request.PageSize)],
            TotalCount = matches.Count,
        };
    }

    private void OpenCreate()
    {
        _creating = true;
        _title = string.Empty;
        _key = string.Empty;
        _locale = ChallengeValidator.DefaultLocaleName;
        _error = null;
    }

    private void CloseCreate() => _creating = false;

    private async Task CreateAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var created = await Programs.CreateAsync(_key.Trim(), _title.Trim(), _locale.Trim(), _disposed.Token);
            Toast.Success($"Program '{created.Title}' created.");
            Navigation.NavigateTo("adminkit_challenges/" + created.Id.ToString("D"));
        }
        catch (ChallengeException ex)
        {
            _error = string.Join(" ", ex.Problems);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteAsync(ChallengeSummary program)
    {
        _error = null;
        if (!await Confirm.ConfirmAsync($"Delete {program.Title}", "The program and its draft days are deleted for good. This cannot be undone.", "Delete", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        try
        {
            await Programs.DeleteAsync(program, _disposed.Token);
            Toast.Success($"Program '{program.Title}' deleted.");
        }
        catch (ChallengeException ex)
        {
            _error = string.Join(" ", ex.Problems);
        }

        if (_table is not null)
        {
            await _table.Reload();
        }
    }
}
