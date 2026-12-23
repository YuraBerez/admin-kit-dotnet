using System.Globalization;
using AdminKit.Data;

namespace AdminKit.Quiz.Pages;

/// <summary>One option in the editor: the key is stable, the label can be corrected.</summary>
internal sealed class OptionForm
{
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;
}

/// <summary>
/// The working copy of one step in the editor. The editor changes this copy; the step in the draft
/// changes only when the admin applies it, so a cancelled edit leaves the draft as it was.
/// </summary>
internal sealed class StepForm
{
    public string Type { get; set; } = AdminQuizStep.InfoType;

    public string FieldKey { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public string BackgroundImageUrl { get; set; } = string.Empty;

    public List<OptionForm> Options { get; } = [];

    public int? Min { get; set; } = 0;

    public int? Max { get; set; } = 10;

    public int? Step { get; set; } = 1;

    public string MinLabel { get; set; } = string.Empty;

    public string MaxLabel { get; set; } = string.Empty;

    public bool IsChoice => Type is AdminQuizStep.SingleType or AdminQuizStep.MultiType;

    public bool HasFieldKey => Type != AdminQuizStep.InfoType;

    /// <summary>A new step of <paramref name="type"/> with the parts that the type needs.</summary>
    public static StepForm New(string type)
    {
        var form = new StepForm { Type = type };
        if (form.IsChoice)
        {
            form.AddOption();
            form.AddOption();
        }

        return form;
    }

    public static StepForm From(QuizStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var form = new StepForm
        {
            Type = step.Type,
            FieldKey = step.FieldKey ?? string.Empty,
            Title = step.Title,
            Text = step.Text ?? string.Empty,
            BackgroundImageUrl = step.BackgroundImageUrl ?? string.Empty,
        };
        foreach (var option in step.Options ?? [])
        {
            form.Options.Add(new OptionForm { Key = option.Key, Label = option.Label });
        }

        if (step.Slider is { } slider)
        {
            form.Min = slider.Min;
            form.Max = slider.Max;
            form.Step = slider.Step;
            form.MinLabel = slider.MinLabel ?? string.Empty;
            form.MaxLabel = slider.MaxLabel ?? string.Empty;
        }

        return form;
    }

    /// <summary>Adds an option with the next free key (<c>option-1</c>, <c>option-2</c>, ...).</summary>
    public OptionForm AddOption()
    {
        var number = Options.Count + 1;
        while (Options.Any(o => o.Key == "option-" + number.ToString(CultureInfo.InvariantCulture)))
        {
            number++;
        }

        var option = new OptionForm { Key = "option-" + number.ToString(CultureInfo.InvariantCulture) };
        Options.Add(option);
        return option;
    }

    /// <summary>
    /// The problems of a slider number that was cleared: the number field holds nothing, which is not the same as 0.
    /// Empty when the step is not a slider or every number is set.
    /// </summary>
    public IReadOnlyList<string> InputProblems()
    {
        List<string> problems = [];
        if (Type == AdminQuizStep.SliderType)
        {
            AddIfEmpty(problems, Min, "Slider min");
            AddIfEmpty(problems, Max, "Slider max");
            AddIfEmpty(problems, Step, "Slider step");
        }

        return problems;
    }

    /// <summary>The step for the draft. A cleared slider number is 0 here: check <see cref="InputProblems"/> first. A part that the type does not use is left out. Values are not validated here.</summary>
    public QuizStep ToStep() => new(
        Type,
        HasFieldKey ? Blank(FieldKey) : null,
        Title.Trim(),
        Blank(Text),
        Blank(BackgroundImageUrl),
        IsChoice ? [.. Options.Select(o => new QuizOption(o.Key.Trim(), o.Label.Trim()))] : null,
        Type == AdminQuizStep.SliderType
            ? new QuizSlider(Min ?? 0, Max ?? 0, Step ?? 0, Blank(MinLabel), Blank(MaxLabel))
            : null);

    private static void AddIfEmpty(List<string> problems, int? value, string name)
    {
        if (value is null)
        {
            problems.Add($"{name}: enter a whole number.");
        }
    }

    private static string? Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
