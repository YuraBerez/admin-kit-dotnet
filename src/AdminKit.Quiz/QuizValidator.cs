using System.Globalization;
using System.Text.RegularExpressions;
using AdminKit.Data;

namespace AdminKit.Quiz;

/// <summary>The rules for the steps of a quiz. Each method returns the problems as text; an empty list means valid.</summary>
internal static partial class QuizValidator
{
    /// <summary>The most steps in a quiz.</summary>
    public const int MaxSteps = 100;

    /// <summary>The most options in a choice step.</summary>
    public const int MaxOptions = 20;

    /// <summary>The longest text of a step.</summary>
    public const int TextMaxLength = 4000;

    /// <summary>The longest option label or slider label.</summary>
    public const int LabelMaxLength = 200;

    /// <summary>The most values a slider can have.</summary>
    public const int MaxSliderValues = 1001;

    private const int OptionKeyMaxLength = 64;

    /// <summary>Whether <paramref name="key"/> is a valid quiz key (a lowercase slug).</summary>
    public static bool IsQuizKey(string? key) => key is { Length: > 0 and <= AdminQuiz.KeyMaxLength } && QuizKeyPattern().IsMatch(key);

    /// <summary>Checks a quiz key and a title.</summary>
    public static List<string> ValidateHeader(string? key, string? title, bool checkKey)
    {
        var problems = new List<string>();
        if (checkKey && !IsQuizKey(key))
        {
            problems.Add("The quiz key must be 1 to 100 characters: lowercase letters, digits, '-' and '_', starting with a letter or a digit.");
        }

        if (string.IsNullOrWhiteSpace(title) || title.Length > AdminQuiz.TitleMaxLength)
        {
            problems.Add($"The title must have 1 to {AdminQuiz.TitleMaxLength} characters.");
        }

        return problems;
    }

    /// <summary>Checks the steps of a draft.</summary>
    public static List<string> ValidateSteps(IReadOnlyList<QuizStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var problems = new List<string>();
        if (steps.Count > MaxSteps)
        {
            problems.Add($"A quiz has at most {MaxSteps} steps.");
        }

        var fieldKeys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < steps.Count; i++)
        {
            ValidateStep(steps[i], $"Step {(i + 1).ToString(CultureInfo.InvariantCulture)}", fieldKeys, problems);
        }

        return problems;
    }

    private static void ValidateStep(QuizStep step, string name, HashSet<string> fieldKeys, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(step.Title) || step.Title.Length > AdminQuizStep.TitleMaxLength)
        {
            problems.Add($"{name}: the title must have 1 to {AdminQuizStep.TitleMaxLength} characters.");
        }

        if (step.Text is { Length: > TextMaxLength })
        {
            problems.Add($"{name}: the text is longer than {TextMaxLength} characters.");
        }

        if (step.BackgroundImageUrl is not null && !IsImageUrl(step.BackgroundImageUrl))
        {
            problems.Add($"{name}: the background image must be an absolute http or https URL, or a path that starts with a single '/', at most {AdminQuizStep.UrlMaxLength} characters.");
        }

        if (!AdminQuizStep.Types.Contains(step.Type))
        {
            problems.Add($"{name}: the type '{step.Type}' is not one of {string.Join(", ", AdminQuizStep.Types)}.");
            return;
        }

        if (step.Type == AdminQuizStep.InfoType)
        {
            if (string.IsNullOrWhiteSpace(step.Text))
            {
                problems.Add($"{name}: an info step needs a text.");
            }

            if (step.FieldKey is not null || step.Options is not null || step.Slider is not null)
            {
                problems.Add($"{name}: an info step has no field key, options or slider.");
            }

            return;
        }

        if (step.FieldKey is null || !FieldKeyPattern().IsMatch(step.FieldKey))
        {
            problems.Add($"{name}: the field key must be 1 to {AdminQuizStep.FieldKeyMaxLength} characters: lowercase letters, digits and '_', starting with a letter.");
        }
        else if (!fieldKeys.Add(step.FieldKey))
        {
            problems.Add($"{name}: the field key '{step.FieldKey}' is used by another step.");
        }

        if (step.Type == AdminQuizStep.SliderType)
        {
            ValidateSlider(step, name, problems);
        }
        else
        {
            ValidateOptions(step, name, problems);
        }
    }

    private static void ValidateOptions(QuizStep step, string name, List<string> problems)
    {
        if (step.Slider is not null)
        {
            problems.Add($"{name}: a choice step has no slider.");
        }

        var options = step.Options;
        if (options is null || options.Count < 2 || options.Count > MaxOptions)
        {
            problems.Add($"{name}: a choice step needs 2 to {MaxOptions} options.");
            return;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (option.Key is null || !OptionKeyPattern().IsMatch(option.Key))
            {
                problems.Add($"{name}: an option key must be 1 to {OptionKeyMaxLength} characters: lowercase letters, digits, '_' and '-', starting with a letter or a digit.");
            }
            else if (!keys.Add(option.Key))
            {
                problems.Add($"{name}: the option key '{option.Key}' is used twice.");
            }

            if (string.IsNullOrWhiteSpace(option.Label) || option.Label.Length > LabelMaxLength)
            {
                problems.Add($"{name}: an option label must have 1 to {LabelMaxLength} characters.");
            }
        }
    }

    private static void ValidateSlider(QuizStep step, string name, List<string> problems)
    {
        if (step.Options is not null)
        {
            problems.Add($"{name}: a slider step has no options.");
        }

        if (step.Slider is not { } slider)
        {
            problems.Add($"{name}: a slider step needs min, max and step.");
            return;
        }

        if (slider.Min >= slider.Max || slider.Step <= 0)
        {
            problems.Add($"{name}: a slider needs min below max and a step above 0.");
        }
        else if (((long)slider.Max - slider.Min) % slider.Step != 0)
        {
            problems.Add($"{name}: the step of a slider must divide max minus min.");
        }
        else if (((long)slider.Max - slider.Min) / slider.Step + 1 > MaxSliderValues)
        {
            problems.Add($"{name}: a slider has at most {MaxSliderValues} values.");
        }

        if (slider.MinLabel is { Length: > LabelMaxLength } || slider.MaxLabel is { Length: > LabelMaxLength })
        {
            problems.Add($"{name}: a slider label is longer than {LabelMaxLength} characters.");
        }
    }

    private static bool IsImageUrl(string url)
    {
        if (url.Length > AdminQuizStep.UrlMaxLength || url.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (url.StartsWith('/'))
        {
            return !url.StartsWith("//", StringComparison.Ordinal) && !url.Contains('\\', StringComparison.Ordinal);
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex QuizKeyPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex FieldKeyPattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex OptionKeyPattern();
}
