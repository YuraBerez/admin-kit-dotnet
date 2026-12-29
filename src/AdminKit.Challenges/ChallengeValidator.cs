using System.Globalization;
using System.Text.RegularExpressions;
using AdminKit.Data;

namespace AdminKit.Challenges;

/// <summary>The rules for a program and its days. Each method returns the problems as text; an empty list means valid.</summary>
internal static partial class ChallengeValidator
{
    /// <summary>The most days in a program.</summary>
    public const int MaxDays = 366;

    /// <summary>The longest lesson in one locale.</summary>
    public const int LessonMaxLength = 4000;

    /// <summary>The longest micro action or cheer in one locale.</summary>
    public const int ShortTextMaxLength = 500;

    /// <summary>The most locales in one text.</summary>
    public const int MaxLocales = 50;

    /// <summary>The default locale of a new program.</summary>
    public const string DefaultLocaleName = "en";

    /// <summary>Whether <paramref name="key"/> is a valid program key (a lowercase slug).</summary>
    public static bool IsProgramKey(string? key) => key is { Length: > 0 and <= AdminChallengeProgram.KeyMaxLength } && ProgramKeyPattern().IsMatch(key);

    /// <summary>Whether <paramref name="locale"/> is a locale tag such as <c>en</c>, <c>uk</c> or <c>pt-BR</c>.</summary>
    public static bool IsLocale(string? locale) => locale is { Length: > 0 and <= AdminChallengeProgram.LocaleMaxLength } && LocalePattern().IsMatch(locale);

    /// <summary>
    /// The canonical case of a locale tag, so that <c>pt-br</c> and <c>pt-BR</c> are one key: the language in
    /// lowercase, a two-letter region in uppercase, a four-letter script in title case, the rest in lowercase.
    /// </summary>
    public static string NormalizeLocale(string locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        var parts = locale.Trim().Split('-');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            parts[i] = i == 0 ? part.ToLowerInvariant()
                : part.Length == 2 && part.All(char.IsAsciiLetter) ? part.ToUpperInvariant()
                : part.Length == 4 && part.All(char.IsAsciiLetter) ? char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant()
                : part.ToLowerInvariant();
        }

        return string.Join('-', parts);
    }

    /// <summary>Gives the days text maps with canonical locale tags; tags that differ only in case collapse to one key (the last one wins).</summary>
    public static IReadOnlyList<ChallengeDay> NormalizeDays(IReadOnlyList<ChallengeDay> days) =>
        [.. days.Select(d => d with { Lesson = NormalizeTexts(d.Lesson)!, MicroAction = NormalizeTexts(d.MicroAction)!, Cheer = NormalizeTexts(d.Cheer)! })];

    /// <summary>
    /// The days as they are published: in each configured locale, a text that is missing or blank gets the text of
    /// the default locale (the source of truth). Locales that are not configured are kept as they are.
    /// </summary>
    public static IReadOnlyList<ChallengeDay> WithFallback(IReadOnlyList<ChallengeDay> days, string defaultLocale, IReadOnlyList<string> locales) =>
        [.. days.Select(d => d with { Lesson = Fill(d.Lesson, defaultLocale, locales), MicroAction = Fill(d.MicroAction, defaultLocale, locales), Cheer = Fill(d.Cheer, defaultLocale, locales) })];

    private static Dictionary<string, string> Fill(IReadOnlyDictionary<string, string> text, string defaultLocale, IReadOnlyList<string> locales)
    {
        var map = new Dictionary<string, string>(text, StringComparer.Ordinal);
        if (!map.TryGetValue(defaultLocale, out var source))
        {
            return map;
        }

        foreach (var locale in locales)
        {
            if (!map.TryGetValue(locale, out var own) || string.IsNullOrWhiteSpace(own))
            {
                map[locale] = source;
            }
        }

        return map;
    }

    private static Dictionary<string, string>? NormalizeTexts(IReadOnlyDictionary<string, string>? text)
    {
        if (text is null)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (locale, value) in text)
        {
            result[locale is null ? string.Empty : NormalizeLocale(locale)] = value;
        }

        return result;
    }

    /// <summary>Whether <paramref name="key"/> is a valid art key.</summary>
    public static bool IsArtKey(string? key) => key is { Length: > 0 and <= AdminChallengeDay.ArtKeyMaxLength } && ArtKeyPattern().IsMatch(key);

    /// <summary>Checks a program key, a title and a default locale.</summary>
    public static List<string> ValidateHeader(string? key, string? title, string? defaultLocale, bool checkKey)
    {
        var problems = new List<string>();
        if (checkKey && !IsProgramKey(key))
        {
            problems.Add("The program key must be 1 to 100 characters: lowercase letters, digits, '-' and '_', starting with a letter or a digit.");
        }

        if (string.IsNullOrWhiteSpace(title) || title.Length > AdminChallengeProgram.TitleMaxLength)
        {
            problems.Add($"The title must have 1 to {AdminChallengeProgram.TitleMaxLength} characters.");
        }

        if (defaultLocale is not null && !IsLocale(defaultLocale))
        {
            problems.Add("The default locale must be a locale tag such as 'en', 'uk' or 'pt-BR'.");
        }

        return problems;
    }

    /// <summary>Checks the days of a draft against the default locale of the program.</summary>
    public static List<string> ValidateDays(IReadOnlyList<ChallengeDay> days, string defaultLocale)
    {
        ArgumentNullException.ThrowIfNull(days);
        var problems = new List<string>();
        if (days.Count > MaxDays)
        {
            problems.Add($"A program has at most {MaxDays} days.");
        }

        for (var i = 0; i < days.Count; i++)
        {
            ValidateDay(days[i], $"Day {(i + 1).ToString(CultureInfo.InvariantCulture)}", defaultLocale, problems);
        }

        return problems;
    }

    private static void ValidateDay(ChallengeDay day, string name, string defaultLocale, List<string> problems)
    {
        ValidateText(day.Lesson, "lesson", LessonMaxLength, name, defaultLocale, problems);
        ValidateText(day.MicroAction, "micro action", ShortTextMaxLength, name, defaultLocale, problems);
        ValidateText(day.Cheer, "cheer", ShortTextMaxLength, name, defaultLocale, problems);
        if (day.ArtKey is not null && !IsArtKey(day.ArtKey))
        {
            problems.Add($"{name}: the art key must be 1 to {AdminChallengeDay.ArtKeyMaxLength} characters: lowercase letters, digits, '_' and '-', starting with a letter or a digit.");
        }
    }

    private static void ValidateText(IReadOnlyDictionary<string, string>? text, string part, int maxLength, string name, string defaultLocale, List<string> problems)
    {
        if (text is null || !text.TryGetValue(defaultLocale, out var main) || string.IsNullOrWhiteSpace(main))
        {
            problems.Add($"{name}: the {part} needs a text in the default locale '{defaultLocale}'.");
        }

        if (text is null)
        {
            return;
        }

        if (text.Count > MaxLocales)
        {
            problems.Add($"{name}: the {part} has more than {MaxLocales} locales.");
        }

        foreach (var (locale, value) in text)
        {
            if (!IsLocale(locale))
            {
                problems.Add($"{name}: '{locale}' is not a locale tag in the {part}.");
            }
            else if (value is null || value.Length > maxLength)
            {
                problems.Add($"{name}: the {part} in '{locale}' is longer than {maxLength} characters.");
            }
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ProgramKeyPattern();

    [GeneratedRegex("^[a-z]{2,3}(-[A-Za-z0-9]{2,8}){0,3}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex LocalePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex ArtKeyPattern();
}
