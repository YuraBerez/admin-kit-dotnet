using AdminKit.Components;
using Microsoft.AspNetCore.Components;

namespace AdminKit.Quiz.Pages;

/// <summary>The code of the quiz list page. Not a contract (the router needs a public type).</summary>
public sealed partial class QuizListPage : IDisposable
{
    private readonly CancellationTokenSource _disposed = new();
    private AdminDataTable<QuizSummary>? _table;
    private string? _error;
    private string _title = string.Empty;
    private string _key = string.Empty;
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
    protected override async Task OnInitializedAsync() => _canManage = await Quizzes.CanManageAsync(_disposed.Token);

    private static string StatusText(QuizSummary quiz) =>
        quiz.State == "published" ? $"Published v{quiz.PublishedVersion}" : quiz.LastVersion > 0 ? "Draft (unpublished)" : "Draft";

    private static string? DeleteBlockedReason(QuizSummary quiz) =>
        quiz.LastVersion > 0 || quiz.State == "published"
            ? "A quiz that was published keeps its snapshots and answers, so it cannot be deleted. Unpublish it instead."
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

    private async Task<AdminDataPage<QuizSummary>> LoadAsync(AdminDataRequest request, CancellationToken cancellationToken)
    {
        var all = await Quizzes.ListAsync(cancellationToken);
        var text = request.Search?.Trim();
        var matches = string.IsNullOrEmpty(text)
            ? all
            : [.. all.Where(q => q.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || q.Key.Contains(text, StringComparison.OrdinalIgnoreCase))];
        var skip = (request.Page - 1) * request.PageSize;
        return new AdminDataPage<QuizSummary>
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
        _error = null;
    }

    private void CloseCreate() => _creating = false;

    private async Task CreateAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            var created = await Quizzes.CreateAsync(_key.Trim(), _title.Trim(), _disposed.Token);
            Toast.Success($"Quiz '{created.Title}' created.");
            Navigation.NavigateTo("adminkit_quiz/" + created.Id.ToString("D"));
        }
        catch (QuizException ex)
        {
            _error = string.Join(" ", ex.Problems);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task DeleteAsync(QuizSummary quiz)
    {
        _error = null;
        if (!await Confirm.ConfirmAsync($"Delete {quiz.Title}", "The quiz and its draft steps are deleted for good. This cannot be undone.", "Delete", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        try
        {
            await Quizzes.DeleteAsync(quiz, _disposed.Token);
            Toast.Success($"Quiz '{quiz.Title}' deleted.");
        }
        catch (QuizException ex)
        {
            _error = string.Join(" ", ex.Problems);
        }

        if (_table is not null)
        {
            await _table.Reload();
        }
    }
}
