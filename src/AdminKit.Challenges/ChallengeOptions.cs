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

    internal void Validate()
    {
        var bad = Locales.FirstOrDefault(l => !ChallengeValidator.IsLocale(l));
        if (bad is not null || Locales.Count > ChallengeValidator.MaxLocales)
        {
            throw new ArgumentException($"ChallengeOptions.Locales must hold at most {ChallengeValidator.MaxLocales} locale tags such as 'uk' or 'pt-BR'; got '{bad}'.", nameof(Locales));
        }
    }
}
