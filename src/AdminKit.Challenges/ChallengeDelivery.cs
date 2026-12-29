using AdminKit.Data;

namespace AdminKit.Challenges;

/// <summary>The storage that <see cref="ChallengeDelivery"/> needs (the program store, or a fake in tests).</summary>
internal interface IChallengeDeliveryStore
{
    Task<ChallengeSnapshot?> GetPublishedAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChallengePublishedInfo>> ListPublishedAsync(CancellationToken cancellationToken);
}

/// <summary>A published program in the list that a host reads.</summary>
/// <param name="ProgramKey">The key of the program.</param>
/// <param name="Title">The title of the program at the time of the publish.</param>
/// <param name="Version">The live snapshot version.</param>
/// <param name="DefaultLocale">The locale that every text has.</param>
/// <param name="DayCount">The number of days.</param>
public sealed record ChallengePublishedInfo(string ProgramKey, string Title, int Version, string DefaultLocale, int DayCount);

/// <summary>The published version of a program, ready to be served to a client.</summary>
/// <param name="ProgramKey">The key of the program.</param>
/// <param name="Version">The published snapshot version.</param>
/// <param name="Json">
/// The JSON document of the snapshot (ADR-0023), to serve as it is with the content type <c>application/json</c>:
/// <c>schemaVersion</c>, <c>programKey</c>, <c>title</c>, <c>defaultLocale</c>, <c>version</c> and <c>days</c> in
/// order (day 1 first). A day has <c>lesson</c>, <c>microAction</c> and <c>cheer</c>, each an object from a locale
/// tag to the text (the default locale is always present, and so is each locale of <see cref="ChallengeOptions.Locales"/>: an empty one has the default text), and when set <c>artKey</c>.
/// Properties without a value are left out.
/// </param>
public sealed record ChallengePublishedDocument(string ProgramKey, int Version, string Json);

/// <summary>
/// The published read model of the challenge programs for the host (ADR-0023). It reads the live snapshot
/// only, so editing a draft never changes what it returns.
/// </summary>
public sealed class ChallengeDelivery
{
    private readonly IChallengeDeliveryStore _store;

    internal ChallengeDelivery(IChallengeDeliveryStore store) => _store = store;

    /// <summary>The live version of the program with <paramref name="programKey"/>, or null when it does not exist or is not published.</summary>
    /// <param name="programKey">The key of the program.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The published document, or null.</returns>
    public async Task<ChallengePublishedDocument?> GetPublishedAsync(string programKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(programKey);
        var snapshot = await _store.GetPublishedAsync(programKey, cancellationToken).ConfigureAwait(false);
        return snapshot is null ? null : new ChallengePublishedDocument(snapshot.ProgramKey, snapshot.Version, ChallengeJson.Write(snapshot));
    }

    /// <summary>Lists the published programs, by key.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>One entry for each published program.</returns>
    public Task<IReadOnlyList<ChallengePublishedInfo>> ListPublishedAsync(CancellationToken cancellationToken = default) =>
        _store.ListPublishedAsync(cancellationToken);
}
