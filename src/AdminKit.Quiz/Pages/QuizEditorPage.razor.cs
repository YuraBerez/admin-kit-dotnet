using AdminKit.Components;
using AdminKit.Data;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.Logging;

namespace AdminKit.Quiz.Pages;

/// <summary>The code of the quiz editor page. Not a contract (the router needs a public type).</summary>
public sealed partial class QuizEditorPage : IDisposable
{
    private readonly CancellationTokenSource _disposed = new();
    private readonly List<QuizStep> _steps = [];
    private List<string> _errors = [];
    private QuizSummary? _quiz;
    private StepEditorContext? _editorContext;
    private StepForm? _form;
    private int _editIndex = -1;
    private string _title = string.Empty;
    private string? _announcement;
    private AdminViewState _state = AdminViewState.Loading;
    private bool _canManage;
    private bool _dirty;
    private bool _busy;
    private bool _stale;

    /// <summary>The ID of the quiz (from the route).</summary>
    [Parameter]
    public Guid Id { get; set; }

    [Inject]
    private QuizService Quizzes { get; set; } = default!;

    [Inject]
    private AdminConfirmDialog Confirm { get; set; } = default!;

    [Inject]
    private AdminToast Toast { get; set; } = default!;

    [Inject]
    private ILogger<QuizEditorPage> Logger { get; set; } = default!;

    private bool _editing => _form is not null;

    private string? SaveBlockedReason =>
        _editing ? "Apply or cancel the step you are editing first."
        : !_dirty ? "There are no changes to save."
        : null;

    private string? PublishBlockedReason =>
        _editing ? "Apply or cancel the step you are editing first."
        : _dirty ? "Save the draft first: a publish uses the saved draft."
        : _steps.Count == 0 ? "Add at least one step to publish."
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
        _canManage = await Quizzes.CanManageAsync(_disposed.Token);
        await LoadAsync();
    }

    private static string StatusText(QuizSummary quiz) => quiz.State == "published"
        ? $"Published: version {quiz.PublishedVersion} is live. Changes to the draft below reach clients only after you publish again."
        : quiz.LastVersion > 0
            ? $"Not published: version {quiz.LastVersion} was published before and is no longer served."
            : "Draft: this quiz was never published.";

    private static Dictionary<string, object> Attrs(string action, string? label = null)
    {
        var attributes = new Dictionary<string, object> { ["data-action"] = action };
        if (label is not null)
        {
            attributes["aria-label"] = label;
        }

        return attributes;
    }

    private Dictionary<string, object> PublishAttrs()
    {
        var attributes = Attrs("publish");
        if (PublishBlockedReason is not null)
        {
            attributes["aria-describedby"] = "quiz-publish-reason";
        }

        return attributes;
    }

    private async Task LoadAsync()
    {
        _state = AdminViewState.Loading;
        try
        {
            var draft = await Quizzes.GetDraftAsync(Id, _disposed.Token);
            if (draft is null)
            {
                _quiz = null;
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

    private void Apply(QuizDraft draft)
    {
        _quiz = draft.Quiz;
        _title = draft.Quiz.Title;
        _steps.Clear();
        _steps.AddRange(draft.Steps);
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

    private void AddStep(string type) => OpenEditor(StepForm.New(type), -1);

    private void EditStep(int index) => OpenEditor(StepForm.From(_steps[index]), index);

    private void OpenEditor(StepForm form, int index)
    {
        _form = form;
        _editIndex = index;
        _errors = [];
        PublishEditor([]);
    }

    private void PublishEditor(IReadOnlyList<string> problems)
    {
        var form = _form!;
        var number = _editIndex < 0 ? _steps.Count + 1 : _editIndex + 1;
        _editorContext = new StepEditorContext(form, _editIndex < 0, number, problems, EventCallback.Factory.Create(this, ApplyStepAsync), EventCallback.Factory.Create(this, CloseEditor), EventCallback.Factory.Create<string>(this, Announce));
    }

    private void Announce(string message) => _announcement = message;

    private void CloseEditor()
    {
        _form = null;
        _editorContext = null;
        _editIndex = -1;
    }

    private Task ApplyStepAsync()
    {
        var inputProblems = _form!.InputProblems();
        if (inputProblems.Count > 0)
        {
            PublishEditor(inputProblems);
            return Task.CompletedTask;
        }

        var candidate = new List<QuizStep>(_steps);
        var step = _form.ToStep();
        if (_editIndex < 0)
        {
            candidate.Add(step);
        }
        else
        {
            candidate[_editIndex] = step;
        }

        var problems = QuizValidator.ValidateSteps(candidate);
        if (problems.Count > 0)
        {
            PublishEditor(problems);
            return Task.CompletedTask;
        }

        var added = _editIndex < 0;
        _steps.Clear();
        _steps.AddRange(candidate);
        _dirty = true;
        _announcement = added ? $"Step {_steps.Count} added." : $"Step {_editIndex + 1} changed.";
        CloseEditor();
        return Task.CompletedTask;
    }

    private void Move(int index, int direction)
    {
        var target = index + direction;
        if (target < 0 || target >= _steps.Count)
        {
            return;
        }

        (_steps[index], _steps[target]) = (_steps[target], _steps[index]);
        _dirty = true;
        _announcement = $"Step moved to position {target + 1} of {_steps.Count}.";
    }

    private async Task DeleteStep(int index)
    {
        var step = _steps[index];
        if (!await Confirm.ConfirmAsync($"Delete step {index + 1}", $"The step '{step.Title}' is removed from the draft when you save.", "Delete step", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        _steps.RemoveAt(index);
        _dirty = true;
        _announcement = $"Step {index + 1} deleted.";
    }

    private async Task SaveAsync()
    {
        await RunAsync(async quiz =>
        {
            _quiz = await Quizzes.SaveDraftAsync(quiz, _title, [.. _steps], _disposed.Token);
            _title = _quiz.Title;
            _dirty = false;
            return "Draft saved.";
        });
    }

    private async Task PublishAsync()
    {
        if (!await Confirm.ConfirmAsync("Publish the quiz", "The saved draft becomes the live version that clients get. Earlier versions are kept.", "Publish", ct: _disposed.Token))
        {
            return;
        }

        await RunAsync(async quiz =>
        {
            _quiz = await Quizzes.PublishAsync(quiz, _disposed.Token);
            return $"Published version {_quiz.PublishedVersion}.";
        });
    }

    private async Task UnpublishAsync()
    {
        if (!await Confirm.ConfirmAsync("Unpublish the quiz", "Clients stop getting this quiz. The snapshots and the answers are kept, and you can publish it again.", "Unpublish", destructive: true, ct: _disposed.Token))
        {
            return;
        }

        await RunAsync(async quiz =>
        {
            _quiz = await Quizzes.UnpublishAsync(quiz, _disposed.Token);
            return "The quiz is not published.";
        });
    }

    // Runs one change. A refused change (invalid input, a changed version) or a store failure is text on the page, never a crash.
    private async Task<bool> RunAsync(Func<QuizSummary, Task<string>> change)
    {
        if (_quiz is null || _busy)
        {
            return false;
        }

        _busy = true;
        _errors = [];
        try
        {
            var message = await change(_quiz);
            _announcement = message;
            Toast.Success(message);
            return true;
        }
        catch (QuizException ex)
        {
            _errors = [.. ex.Problems];
            _stale = ex.Kind is QuizError.Conflict or QuizError.NotFound;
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

    [LoggerMessage(EventId = 1401, Level = LogLevel.Error, Message = "A change of the quiz failed.")]
    private static partial void LogChangeFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1400, Level = LogLevel.Warning, Message = "The quiz could not be loaded.")]
    private static partial void LogLoadFailed(ILogger logger, Exception exception);
}
