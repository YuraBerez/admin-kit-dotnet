using AdminKit.Data;

namespace AdminKit.Challenges.Pages;

/// <summary>
/// The working copy of one day in the editor. The text fields edit one locale at a time (the active locale);
/// the texts of every other locale are kept, so a day never loses a translation here. The day in the draft
/// changes only when the admin applies the copy.
/// </summary>
internal sealed class DayForm
{
    /// <summary>The three texts of a day, in the order that the editor shows them.</summary>
    public static readonly IReadOnlyList<string> Parts = ["lesson", "micro action", "cheer"];

    private readonly Dictionary<string, string>[] _texts = [new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal)];

    private DayForm(string defaultLocale, IEnumerable<string> locales)
    {
        DefaultLocale = defaultLocale;
        ActiveLocale = defaultLocale;
        Locales = [defaultLocale, .. locales.Where(l => !string.Equals(l, defaultLocale, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The source-of-truth locale of the program.</summary>
    public string DefaultLocale { get; }

    /// <summary>The locale that the text fields edit now.</summary>
    public string ActiveLocale { get; private set; }

    /// <summary>The tabs: the default locale first, then the configured ones and any other locale that the day already has.</summary>
    public IReadOnlyList<string> Locales { get; }

    public string Lesson
    {
        get => Get(0, ActiveLocale);
        set => _texts[0][ActiveLocale] = value ?? string.Empty;
    }

    public string MicroAction
    {
        get => Get(1, ActiveLocale);
        set => _texts[1][ActiveLocale] = value ?? string.Empty;
    }

    public string Cheer
    {
        get => Get(2, ActiveLocale);
        set => _texts[2][ActiveLocale] = value ?? string.Empty;
    }

    public string ArtKey { get; set; } = string.Empty;

    /// <summary>An empty day for a program.</summary>
    public static DayForm New(string defaultLocale, IEnumerable<string>? locales = null) => new(defaultLocale, locales ?? []);

    /// <summary>A copy of <paramref name="day"/>.</summary>
    public static DayForm From(ChallengeDay day, string defaultLocale, IEnumerable<string>? locales = null)
    {
        ArgumentNullException.ThrowIfNull(day);
        var found = day.Lesson.Keys.Concat(day.MicroAction.Keys).Concat(day.Cheer.Keys).Order(StringComparer.Ordinal);
        var form = new DayForm(defaultLocale, (locales ?? []).Concat(found));
        IReadOnlyDictionary<string, string>[] from = [day.Lesson, day.MicroAction, day.Cheer];
        for (var i = 0; i < from.Length; i++)
        {
            foreach (var (locale, text) in from[i])
            {
                form._texts[i][locale] = text;
            }
        }

        form.ArtKey = day.ArtKey ?? string.Empty;
        return form;
    }

    /// <summary>Shows the texts of <paramref name="locale"/> in the fields.</summary>
    public void Select(string locale)
    {
        if (Locales.Contains(locale))
        {
            ActiveLocale = locale;
        }
    }

    /// <summary>The parts that have no text in <paramref name="locale"/> and so fall back to the default locale at publish. Empty for the default locale.</summary>
    public IReadOnlyList<string> FallbackParts(string locale) =>
        string.Equals(locale, DefaultLocale, StringComparison.Ordinal)
            ? []
            : [.. Parts.Where((_, i) => string.IsNullOrWhiteSpace(Get(i, locale)))];

    /// <summary>The text of the default locale for a part (index 0 lesson, 1 micro action, 2 cheer), shown as the fallback.</summary>
    public string DefaultText(int part) => Get(part, DefaultLocale);

    /// <summary>The day for the draft. Values are trimmed and blank texts are left out; they are not validated here.</summary>
    public ChallengeDay ToDay() => new(Map(0), Map(1), Map(2), string.IsNullOrWhiteSpace(ArtKey) ? null : ArtKey.Trim());

    private string Get(int part, string locale) => _texts[part].GetValueOrDefault(locale, string.Empty);

    private Dictionary<string, string> Map(int part) =>
        _texts[part].Where(p => !string.IsNullOrWhiteSpace(p.Value)).ToDictionary(p => p.Key, p => p.Value.Trim(), StringComparer.Ordinal);
}
