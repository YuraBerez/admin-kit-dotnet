using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdminKit.Challenges;

/// <summary>
/// One day of a program, in the draft and in a snapshot. Each text is a map from a locale tag
/// (<c>en</c>, <c>uk</c>, <c>pt-BR</c>) to the text; the default locale of the program must be in each map.
/// The day number is the place in the list plus one.
/// </summary>
/// <param name="Lesson">The lesson of the day.</param>
/// <param name="MicroAction">The small action that the person does today.</param>
/// <param name="Cheer">The encouragement that the person gets after the action.</param>
/// <param name="ArtKey">The optional key of the art of the day; the host maps it to an image.</param>
internal sealed record ChallengeDay(
    IReadOnlyDictionary<string, string> Lesson,
    IReadOnlyDictionary<string, string> MicroAction,
    IReadOnlyDictionary<string, string> Cheer,
    string? ArtKey = null);

/// <summary>The text part of a day, as stored in the payload column.</summary>
internal sealed record ChallengeDayPayload(
    IReadOnlyDictionary<string, string> Lesson,
    IReadOnlyDictionary<string, string> MicroAction,
    IReadOnlyDictionary<string, string> Cheer);

/// <summary>The immutable document of a published version.</summary>
/// <param name="SchemaVersion">The version of this document format.</param>
/// <param name="ProgramKey">The key of the program.</param>
/// <param name="Title">The title of the program at the time of the publish.</param>
/// <param name="DefaultLocale">The locale that every text has.</param>
/// <param name="Version">The snapshot version, from 1.</param>
/// <param name="Days">The days in order (day 1 first).</param>
internal sealed record ChallengeSnapshot(int SchemaVersion, string ProgramKey, string Title, string DefaultLocale, int Version, IReadOnlyList<ChallengeDay> Days)
{
    /// <summary>The current format of the document.</summary>
    public const int CurrentSchemaVersion = 1;
}

/// <summary>The row of a program as the admin lists it. <paramref name="LastVersion"/> is the newest snapshot version (0 when never published).</summary>
internal sealed record ChallengeSummary(Guid Id, string Key, string Title, string DefaultLocale, string State, int? PublishedVersion, int Version, DateTimeOffset UpdatedAt, int LastVersion = 0);

/// <summary>A program with its draft days.</summary>
internal sealed record ChallengeDraft(ChallengeSummary Program, IReadOnlyList<ChallengeDay> Days);

/// <summary>The JSON of the stored documents.</summary>
internal static class ChallengeJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("The document is empty.");

    /// <summary>
    /// Reads a stored snapshot and checks its format: a known <c>schemaVersion</c> and the parts of each day.
    /// A snapshot that fails is reported as invalid, not as a later null reference.
    /// </summary>
    /// <exception cref="InvalidDataException">The document is not a snapshot that this version can read.</exception>
    public static ChallengeSnapshot ReadSnapshot(string json)
    {
        ChallengeSnapshot snapshot;
        try
        {
            snapshot = Read<ChallengeSnapshot>(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The challenge snapshot is invalid: " + ex.Message, ex);
        }

        if (snapshot.SchemaVersion != ChallengeSnapshot.CurrentSchemaVersion)
        {
            throw new InvalidDataException($"The challenge snapshot has schemaVersion {snapshot.SchemaVersion}; this version of AdminKit.Challenges reads {ChallengeSnapshot.CurrentSchemaVersion}. Update the package.");
        }

        if (snapshot.Days is null || snapshot.ProgramKey is null || snapshot.Title is null || snapshot.DefaultLocale is null)
        {
            throw new InvalidDataException("The challenge snapshot is invalid: key, title, default locale and days are required.");
        }

        foreach (var day in snapshot.Days)
        {
            if (day is not { Lesson: not null, MicroAction: not null, Cheer: not null })
            {
                throw new InvalidDataException("The challenge snapshot is invalid: a day lacks its lesson, micro action or cheer.");
            }
        }

        return snapshot;
    }
}
