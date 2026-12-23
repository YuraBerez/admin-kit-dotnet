using Microsoft.AspNetCore.Components;

namespace AdminKit.Quiz.Pages;

/// <summary>What the editor page gives to the step editor: the working copy, the problems and the two exits.</summary>
internal sealed class StepEditorContext(StepForm form, bool isNew, int number, IReadOnlyList<string> problems, EventCallback apply, EventCallback cancel, EventCallback<string> announce)
{
    public StepForm Form { get; } = form;

    public bool IsNew { get; } = isNew;

    /// <summary>The position of the step in the quiz, from 1.</summary>
    public int Number { get; } = number;

    public IReadOnlyList<string> Problems { get; } = problems;

    public EventCallback Apply { get; } = apply;

    public EventCallback Cancel { get; } = cancel;

    /// <summary>Tells the live region of the page what changed (an option added or removed).</summary>
    public EventCallback<string> Announce { get; } = announce;
}
