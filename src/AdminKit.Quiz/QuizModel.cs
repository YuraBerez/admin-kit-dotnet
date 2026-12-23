using System.Text.Json;
using System.Text.Json.Serialization;
using AdminKit.Data;

namespace AdminKit.Quiz;

/// <summary>One option of a choice step. The key is stable: answers store it, never the label.</summary>
/// <param name="Key">The stable key, for example <c>weekly</c>.</param>
/// <param name="Label">The text that the client shows.</param>
internal sealed record QuizOption(string Key, string Label);

/// <summary>The range of a slider step. A value is <c>Min + n * Step</c> up to <c>Max</c>.</summary>
internal sealed record QuizSlider(int Min, int Max, int Step, string? MinLabel = null, string? MaxLabel = null);

/// <summary>One step of a quiz, in the draft and in a snapshot.</summary>
/// <param name="Type">One of <see cref="AdminQuizStep.Types"/>.</param>
/// <param name="FieldKey">The stable key of the answer; null for an info step.</param>
/// <param name="Title">The title of the step.</param>
/// <param name="Text">The text of an info step; an optional description of a question.</param>
/// <param name="BackgroundImageUrl">The optional background image.</param>
/// <param name="Options">The options of a single or multi choice step.</param>
/// <param name="Slider">The range of a slider step.</param>
internal sealed record QuizStep(
    string Type,
    string? FieldKey,
    string Title,
    string? Text = null,
    string? BackgroundImageUrl = null,
    IReadOnlyList<QuizOption>? Options = null,
    QuizSlider? Slider = null);

/// <summary>The type-specific part of a draft step, as stored in the payload column.</summary>
internal sealed record QuizStepPayload(string? Text, IReadOnlyList<QuizOption>? Options, QuizSlider? Slider);

/// <summary>The immutable document of a published version.</summary>
/// <param name="SchemaVersion">The version of this document format.</param>
/// <param name="QuizKey">The key of the quiz.</param>
/// <param name="Title">The title of the quiz at the time of the publish.</param>
/// <param name="Version">The snapshot version, from 1.</param>
/// <param name="Steps">The steps in order.</param>
internal sealed record QuizSnapshot(int SchemaVersion, string QuizKey, string Title, int Version, IReadOnlyList<QuizStep> Steps)
{
    /// <summary>The current format of the document.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>The row of a quiz as the admin lists it. <paramref name="LastVersion"/> is the newest snapshot version (0 when the quiz was never published).</summary>
internal sealed record QuizSummary(Guid Id, string Key, string Title, string State, int? PublishedVersion, int Version, DateTimeOffset UpdatedAt, int LastVersion = 0);

/// <summary>A quiz with its draft steps.</summary>
internal sealed record QuizDraft(QuizSummary Quiz, IReadOnlyList<QuizStep> Steps);

/// <summary>The JSON of the stored documents.</summary>
internal static class QuizJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The document is empty.");

    /// <summary>
    /// Reads a stored snapshot and checks its format: a known <c>schemaVersion</c> and the parts that each
    /// step type needs. A snapshot that fails is reported as invalid, not as a later null reference.
    /// </summary>
    /// <exception cref="InvalidDataException">The document is not a snapshot that this version can read.</exception>
    public static QuizSnapshot ReadSnapshot(string json)
    {
        QuizSnapshot snapshot;
        try
        {
            snapshot = Read<QuizSnapshot>(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The quiz snapshot is invalid: " + ex.Message, ex);
        }

        if (snapshot.SchemaVersion != QuizSnapshot.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"The quiz snapshot has schemaVersion {snapshot.SchemaVersion}; this version of AdminKit.Quiz reads {QuizSnapshot.CurrentSchemaVersion}. Update the package.");
        }

        if (snapshot.Steps is null || snapshot.QuizKey is null || snapshot.Title is null)
        {
            throw new InvalidDataException("The quiz snapshot is invalid: key, title and steps are required.");
        }

        foreach (var step in snapshot.Steps)
        {
            var ok = step is not null && step.Type switch
            {
                AdminQuizStep.SingleType or AdminQuizStep.MultiType => step.FieldKey is not null && step.Options is { Count: > 0 } && step.Options.All(o => o is { Key: not null }),
                AdminQuizStep.SliderType => step.FieldKey is not null && step.Slider is { Step: > 0 },
                AdminQuizStep.InfoType => true,
                _ => false,
            };
            if (!ok)
            {
                throw new InvalidDataException("The quiz snapshot is invalid: a step has an unknown type or lacks the parts of its type.");
            }
        }

        return snapshot;
    }
}
