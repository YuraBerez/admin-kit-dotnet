namespace AdminKit.Challenges;

/// <summary>The settings of the challenges module.</summary>
public sealed class ChallengeOptions
{
    /// <summary>
    /// The locale tags that the day editor offers as tabs, besides the default locale of each program
    /// (for example <c>uk</c> or <c>pt-BR</c>). The default locale is the source of truth: a text that is
    /// empty in one of these locales is published as the text of the default locale. The list is empty by default.
    /// </summary>
    public IList<string> Locales { get; } = [];

    /// <summary>The valid locales in canonical case, without duplicates.</summary>
    internal IReadOnlyList<string> Normalized() =>
        [.. Locales.Where(ChallengeValidator.IsLocale).Select(ChallengeValidator.NormalizeLocale).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Refuses a locale tag that is not valid, and a list that with the default locale of a program would exceed
    /// <see cref="ChallengeValidator.MaxLocales"/> locales in one text. The default locale is not known here, so
    /// one slot is kept for it.
    /// </summary>
    internal void Validate()
    {
        var bad = Locales.FirstOrDefault(l => !ChallengeValidator.IsLocale(l));
        if (bad is not null)
        {
            throw new ArgumentException($"ChallengeOptions.Locales must hold locale tags such as 'uk' or 'pt-BR'; got '{bad}'.", nameof(Locales));
        }

        var distinct = Normalized().Count;
        var limit = ChallengeValidator.MaxLocales - 1;
        if (distinct > limit)
        {
            throw new ArgumentException($"ChallengeOptions.Locales must hold at most {limit} distinct locale tags, because the default locale of a program is one of the {ChallengeValidator.MaxLocales} locales of a text; got {distinct}.", nameof(Locales));
        }
    }
}
