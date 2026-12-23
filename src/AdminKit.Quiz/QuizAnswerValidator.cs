using System.Globalization;
using System.Text.Json;
using AdminKit.Data;

namespace AdminKit.Quiz;

/// <summary>
/// Checks the answers of a session against the snapshot that the client saw. The answers are a JSON
/// object that maps the field key of a question to its value: an option key (single choice), an array
/// of different option keys (multi choice) or an integer on the slider grid. The intake service (a later
/// issue) calls it before it stores a row of <see cref="AdminQuizSession"/>.
/// </summary>
internal static class QuizAnswerValidator
{
    /// <summary>The most bytes (UTF-8) of the answers document.</summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>Checks <paramref name="answersJson"/>; an empty list means valid.</summary>
    /// <param name="snapshot">The published version that the client answered.</param>
    /// <param name="answersJson">The answers document.</param>
    /// <param name="requireComplete">True when every question must have an answer (the last send).</param>
    public static List<string> Validate(QuizSnapshot snapshot, string answersJson, bool requireComplete)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(answersJson);
        var problems = new List<string>();
        if (System.Text.Encoding.UTF8.GetByteCount(answersJson) > MaxBytes)
        {
            return ["The answers are too large."];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(answersJson);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return ["The answers are not valid JSON."];
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ["The answers must be a JSON object."];
            }

            var questions = snapshot.Steps.Where(s => s.FieldKey is not null).ToDictionary(s => s.FieldKey!, StringComparer.Ordinal);
            var given = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!given.Add(property.Name))
                {
                    problems.Add($"'{property.Name}' is given twice.");
                }
                else if (!questions.TryGetValue(property.Name, out var step))
                {
                    problems.Add($"'{property.Name}' is not a question of this quiz.");
                }
                else if (CheckValue(step, property.Value) is { } problem)
                {
                    problems.Add($"'{property.Name}': {problem}");
                }
            }

            if (requireComplete)
            {
                problems.AddRange(questions.Keys.Where(k => !given.Contains(k)).Select(k => $"'{k}' has no answer."));
            }
        }

        return problems;
    }

    private static string? CheckValue(QuizStep step, JsonElement value)
    {
        switch (step.Type)
        {
            case AdminQuizStep.SingleType:
                return value.ValueKind == JsonValueKind.String && step.Options!.Any(o => o.Key == value.GetString())
                    ? null
                    : "the value must be the key of one option.";
            case AdminQuizStep.MultiType:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    return "the value must be an array of option keys.";
                }

                var keys = value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList();
                if (keys.Count == 0 || keys.Any(k => k is null || step.Options!.All(o => o.Key != k)) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count)
                {
                    return "the value must list one or more different option keys.";
                }

                return null;
            default:
                var slider = step.Slider!;
                return value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt32(out var number)
                    && number >= slider.Min && number <= slider.Max && ((long)number - slider.Min) % slider.Step == 0
                    ? null
                    : string.Create(CultureInfo.InvariantCulture, $"the value must be a whole number from {slider.Min} to {slider.Max} in steps of {slider.Step}.");
        }
    }
}
