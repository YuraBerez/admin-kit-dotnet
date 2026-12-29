namespace AdminKit.Challenges.Tests;

internal static class ChallengeFixtures
{
    public static Dictionary<string, string> Text(string en, string? uk = null)
    {
        var map = new Dictionary<string, string> { ["en"] = en };
        if (uk is not null)
        {
            map["uk"] = uk;
        }

        return map;
    }

    public static ChallengeDay Day(string lesson = "Lesson", string action = "Do it", string cheer = "Well done", string? art = null) =>
        new(Text(lesson), Text(action), Text(cheer), art);

    public static ChallengeDay Translated(string art = "sunrise") =>
        new(Text("Lesson", "Урок"), Text("Do it", "Зроби це"), Text("Well done", "Молодець"), art);

    public static ChallengeSnapshot Snapshot(params ChallengeDay[] days) => new(ChallengeSnapshot.CurrentSchemaVersion, "morning", "Morning", "en", 1, days);
}
