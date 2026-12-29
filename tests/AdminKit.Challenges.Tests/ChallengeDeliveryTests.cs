using System.Text.Json;

namespace AdminKit.Challenges.Tests;

public sealed class ChallengeDeliveryTests
{
    private sealed class FakeStore(params ChallengeSnapshot[] live) : IChallengeDeliveryStore
    {
        public Task<ChallengeSnapshot?> GetPublishedAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(live.FirstOrDefault(s => s.ProgramKey == key));

        public Task<IReadOnlyList<ChallengePublishedInfo>> ListPublishedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChallengePublishedInfo>>([.. live.Select(s => new ChallengePublishedInfo(s.ProgramKey, s.Title, s.Version, s.DefaultLocale, s.Days.Count))]);
    }

    [Fact]
    public async Task A_published_program_is_served_as_the_snapshot_JSON()
    {
        var delivery = new ChallengeDelivery(new FakeStore(ChallengeFixtures.Snapshot(ChallengeFixtures.Translated())));

        var document = await delivery.GetPublishedAsync("morning");

        Assert.Equal(("morning", 1), (document!.ProgramKey, document.Version));
        var root = JsonDocument.Parse(document.Json).RootElement;
        Assert.Equal("en", root.GetProperty("defaultLocale").GetString());
        var day = root.GetProperty("days")[0];
        Assert.Equal("Урок", day.GetProperty("lesson").GetProperty("uk").GetString());
        Assert.Equal("Do it", day.GetProperty("microAction").GetProperty("en").GetString());
        Assert.Equal("Молодець", day.GetProperty("cheer").GetProperty("uk").GetString());
        Assert.Equal("sunrise", day.GetProperty("artKey").GetString());
    }

    [Fact]
    public async Task An_unknown_or_unpublished_program_is_null_and_a_null_key_is_refused()
    {
        var delivery = new ChallengeDelivery(new FakeStore());

        Assert.Null(await delivery.GetPublishedAsync("missing"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => delivery.GetPublishedAsync(null!));
    }

    [Fact]
    public async Task The_list_has_one_entry_for_each_published_program()
    {
        var delivery = new ChallengeDelivery(new FakeStore(ChallengeFixtures.Snapshot(ChallengeFixtures.Day(), ChallengeFixtures.Day())));

        var list = await delivery.ListPublishedAsync();

        Assert.Equal(new ChallengePublishedInfo("morning", "Morning", 1, "en", 2), Assert.Single(list));
    }
}
