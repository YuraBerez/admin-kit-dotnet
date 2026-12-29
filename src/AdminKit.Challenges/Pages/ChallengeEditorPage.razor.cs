using AdminKit.Components;
using AdminKit.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;

namespace AdminKit.Challenges.Pages;

/// <summary>The code of the program editor page. Not a contract (the router needs a public type).</summary>
public sealed partial class ChallengeEditorPage : IDisposable
{
    private readonly CancellationTokenSource _disposed = new();
    private readonly List<ChallengeDay> _days = [];
    private List<string> _errors = [];
    private ChallengeSummary? _program;
    private List<string> _dayProblems = [];
    private DayForm? _form;
    private int _editIndex = -1;
    private string _title = string.Empty;
    private string? _announcement;
    private AdminViewState _state = AdminViewState.Loading;
    private bool _canManage;
    private bool _dirty;
    private bool _busy;
    private bool _stale;

    /// <summary>The ID of the program (from the route).</summary>
    [Parameter]
    public Guid Id { get; set; }

    [Inject]
    private ChallengeService Programs { get; set; } = default!;

    [Inject]
    private ChallengeOptions Options { get; set; } = default!;

    [Inject]
    private AdminConfirmDialog Confirm { get; set; } = default!;

    [Inject]
    private AdminToast Toast { get; set; } = default!;

    [Inject]
    private ILogger<ChallengeEditorPage> Logger { get; set; } = default!;

    private bool _editing => _form is not null;

    private string? SaveBlockedReason =>
        _editing ? "Apply or cancel the day you are editing first."
        : !_dirty ? "There are no changes to save."
        : null;

    private string? PublishBlockedReason =>
        _editing ? "Apply or cancel the day you are editing first."
        : _dirty ? "Save the draft first: a publish uses the saved draft."
        : _days.Count == 0 ? "Add at least one day to publish."
        : null;

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed.Cancel();
        _disposed.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task OnParametersSetAsync()
    {
        _canManage = await Programs.CanManageAsync(_disposed.Token);
        await LoadAsync();
    }

    private static string StatusText(ChallengeSummary program) => program.State == "published"
        ? $"Published: version {program.PublishedVersion} is live. Changes to the draft below reach clients only after you publish again."
        : program.LastVersion > 0
            ? $"Not published: version {program.LastVersion} was published before and is no longer served."
            : "Draft: this program was never published.";

    private static string Summary(ChallengeDay day) =>
        day.MicroAction.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "(no text)";

    private static Dictionary<string, object> Attrs(string action, string? label = null)
    {
        var attributes = new Dictionary<string, object> { ["data-action"] = action };
        if (label is not null)
        {
            attributes["aria-label"] = label;
        }

        return attributes;
    }

    private static Dictionary<string, object> TabAttrs(string locale, bool active, IReadOnlyList<string> fallbackParts)
    {
        var attributes = Attrs("locale-tab");
        attributes["aria-pressed"] = active ? "true" : "false";
        attributes["data-locale"] = locale;
        attributes["data-fallback"] = fallbackParts.Count == 0 ? "none" : fallbackParts.Count == DayForm.Parts.Count ? "all" : "some";
        return attributes;
    }

    // The default text, shown in an empty field of another locale so the admin sees what is published.
    private static string? FallbackHint(DayForm form, int part) =>
        form.ActiveLocale == form.DefaultLocale || string.IsNullOrWhiteSpace(form.DefaultText(part)) ? null : $"{form.DefaultLocale}: {form.DefaultText(part)}";

    private Dictionary<string, object> PublishAttrs()
    {
        var attributes = Attrs("publish");
        if (PublishBlockedReason is not null)
        {
            attributes["aria-describedby"] = "program-publish-reason";
        }

        return attributes;
    }

    private async Task LoadAsync()
    {
        _state = AdminViewState.Loading;
        try
        {
            var draft = await Programs.GetDraftAsync(Id, _disposed.Token);
            if (draft is null)
            {
                _program = null;
                _state = AdminViewState.Empty;
                return;
            }

            Apply(draft);
            _state = AdminViewState.Ready;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AdminForbiddenException and not OutOfMemoryException)
        {
            LogLoadFailed(Logger, ex);
            _state = AdminViewState.Error;
        }
    }

    private void Apply(ChallengeDraft draft)
    {
        _program = draft.Program;
        _title = draft.Program.Title;
        _days.Clear();
        _days.AddRange(draft.Days);
        _errors = [];
        _stale = false;
        _dirty = false;
        CloseEditor();
    }

    private async Task ReloadAsync()
    {
        if (_dirty && !await Confirm.ConfirmAsync("Discard your changes", "The draft is loaded again and the changes that you did not save are lost.", "Discard changes", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        await LoadAsync();
    }

    private async Task LeavingAsync(LocationChangingContext context)
    {
        if (!_dirty)
        {
            return;
        }

        if (!await Confirm.ConfirmAsync("Leave without saving", "The draft has changes that you did not save. They are lost when you leave.", "Leave", destructive: true, ct: _disposed.Token))
        {
            context.PreventNavigation();
        }
    }

    private void TitleChanged(string title)
    {
        _title = title;
        _dirty = true;
    }

    private void AddDay() => OpenEditor(DayForm.New(_program!.DefaultLocale, Options.Normalized()), -1);

    private void EditDay(int index) => OpenEditor(DayForm.From(_days[index], _program!.DefaultLocale, Options.Normalized()), index);

    private void OpenEditor(DayForm form, int index)
    {
        _form = form;
        _editIndex = index;
        _errors = [];
        _dayProblems = [];
    }

    private void CloseEditor()
    {
        _form = null;
        _editIndex = -1;
        _dayProblems = [];
    }

    private void ApplyDay()
    {
        var candidate = new List<ChallengeDay>(_days);
        var day = _form!.ToDay();
        if (_editIndex < 0)
        {
            candidate.Add(day);
        }
        else
        {
            candidate[_editIndex] = day;
        }

        var problems = ChallengeValidator.ValidateDays(candidate, _program!.DefaultLocale);
        if (problems.Count > 0)
        {
            _dayProblems = problems;
            return;
        }

        var added = _editIndex < 0;
        _days.Clear();
        _days.AddRange(candidate);
        _dirty = true;
        _announcement = added ? $"Day {_days.Count} added." : $"Day {_editIndex + 1} changed.";
        CloseEditor();
    }

    private void Move(int index, int direction)
    {
        var target = index + direction;
        if (target < 0 || target >= _days.Count)
        {
            return;
        }

        (_days[index], _days[target]) = (_days[target], _days[index]);
        _dirty = true;
        _announcement = $"Day moved to position {target + 1} of {_days.Count}.";
    }

    private async Task DeleteDay(int index)
    {
        if (!await Confirm.ConfirmAsync($"Delete day {index + 1}", $"Day {index + 1} is removed from the draft when you save. The later days move up by one.", "Delete day", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        _days.RemoveAt(index);
        _dirty = true;
        _announcement = $"Day {index + 1} deleted.";
    }

    private async Task SaveAsync()
    {
        await RunAsync(async program =>
        {
            _program = await Programs.SaveDraftAsync(program, _title, [.. _days], _disposed.Token);
            _title = _program.Title;
            _dirty = false;
            return "Draft saved.";
        });
    }

    private async Task PublishAsync()
    {
        if (!await Confirm.ConfirmAsync("Publish the program", "The saved draft becomes the live version that clients get. Earlier versions are kept.", "Publish", ct: _disposed.Token))
        {
            return;
        }

        await RunAsync(async program =>
        {
            _program = await Programs.PublishAsync(program, _disposed.Token);
            return $"Published version {_program.PublishedVersion}.";
        });
    }

    private async Task UnpublishAsync()
    {
        if (!await Confirm.ConfirmAsync("Unpublish the program", "Clients stop getting this program. The snapshots are kept, and you can publish it again.", "Unpublish", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        await RunAsync(async program =>
        {
            _program = await Programs.UnpublishAsync(program, _disposed.Token);
            return "The program is not published.";
        });
    }

    // Runs one change. A refused change (invalid input, a changed version) or a store failure is text on the page, never a crash.
    private async Task<bool> RunAsync(Func<ChallengeSummary, Task<string>> change)
    {
        if (_program is null || _busy)
        {
            return false;
        }

        _busy = true;
        _errors = [];
        try
        {
            var message = await change(_program);
            _announcement = message;
            Toast.Success(message);
            return true;
        }
        catch (ChallengeException ex)
        {
            _errors = [.. ex.Problems];
            _stale = ex.Kind is ChallengeError.Conflict or ChallengeError.NotFound;
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AdminForbiddenException and not OutOfMemoryException)
        {
            // A store failure (a database error): text on the page, and the draft in memory stays as it is.
            LogChangeFailed(Logger, ex);
            _errors = ["The change could not be completed. Your draft is kept; try again."];
            _stale = false;
            return false;
        }
        finally
        {
            _busy = false;
        }
    }

    [LoggerMessage(EventId = 1401, Level = LogLevel.Error, Message = "A change of the program failed.")]
    private static partial void LogChangeFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1400, Level = LogLevel.Warning, Message = "The program could not be loaded.")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
