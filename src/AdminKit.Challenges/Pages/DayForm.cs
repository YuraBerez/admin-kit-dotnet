using AdminKit.Data;

namespace AdminKit.Challenges.Pages;

/// <summary>
/// The working copy of one day in the editor. The editor changes the texts of the default locale; the texts of
/// other locales are kept as they are, so a day that has translations never loses them here. The day in the draft
/// changes only when the admin applies the copy.
/// </summary>
internal sealed class DayForm
{
    private readonly Dictionary<string, string> _lesson = [];
    private readonly Dictionary<string, string> _microAction = [];
    private readonly Dictionary<string, string> _cheer = [];

    private DayForm(string defaultLocale) => DefaultLocale = defaultLocale;

    /// <summary>The locale that the text fields edit.</summary>
    public string DefaultLocale { get; }

    public string Lesson { get; set; } = string.Empty;

    public string MicroAction { get; set; } = string.Empty;

    public string Cheer { get; set; } = string.Empty;

    public string ArtKey { get; set; } = string.Empty;

    /// <summary>An empty day for a program.</summary>
    public static DayForm New(string defaultLocale) => new(defaultLocale);

    /// <summary>A copy of <paramref name="day"/>.</summary>
    public static DayForm From(ChallengeDay day, string defaultLocale)
    {
        ArgumentNullException.ThrowIfNull(day);
        var form = new DayForm(defaultLocale);
        Copy(day.Lesson, form._lesson);
        Copy(day.MicroAction, form._microAction);
        Copy(day.Cheer, form._cheer);
        form.Lesson = form._lesson.GetValueOrDefault(defaultLocale, string.Empty);
        form.MicroAction = form._microAction.GetValueOrDefault(defaultLocale, string.Empty);
        form.Cheer = form._cheer.GetValueOrDefault(defaultLocale, string.Empty);
        form.ArtKey = day.ArtKey ?? string.Empty;
        return form;
    }

    /// <summary>The day for the draft. Values are not validated here.</summary>
    public ChallengeDay ToDay() => new(
        With(_lesson, Lesson),
        With(_microAction, MicroAction),
        With(_cheer, Cheer),
        string.IsNullOrWhiteSpace(ArtKey) ? null : ArtKey.Trim());

    private static void Copy(IReadOnlyDictionary<string, string> from, Dictionary<string, string> to)
    {
        foreach (var (locale, text) in from)
        {
            to[locale] = text;
        }
    }

    private Dictionary<string, string> With(Dictionary<string, string> others, string text)
    {
        var map = new Dictionary<string, string>(others, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            map.Remove(DefaultLocale);
        }
        else
        {
            map[DefaultLocale] = text.Trim();
        }

        return map;
    }
}
