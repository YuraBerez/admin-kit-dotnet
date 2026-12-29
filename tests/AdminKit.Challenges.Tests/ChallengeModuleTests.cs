using System.Text.Json;
using AdminKit.Data;

namespace AdminKit.Challenges.Tests;

public sealed class ChallengeModuleTests
{
    [Fact]
    public void The_module_has_a_reserved_prefix_ID_and_two_permissions_in_it()
    {
        var module = new ChallengesModule();

        Assert.Equal("adminkit_challenges", module.Id);
        Assert.StartsWith(module.Id + ".", ChallengePermissions.View, StringComparison.Ordinal);
        Assert.StartsWith(module.Id + ".", ChallengePermissions.Manage, StringComparison.Ordinal);
        Assert.NotEmpty(module.DisplayName);
    }

    [Fact]
    public void AddChallenges_refuses_a_null_builder() =>
        Assert.Throws<ArgumentNullException>(() => AdminKitBuilderChallengesExtensions.AddChallenges(null!));

    [Fact]
    public void The_options_normalize_the_locales_and_validate_refuses_a_bad_one()
    {
        var options = new ChallengeOptions { Locales = { "pt-br", "uk", "PT-BR" } };

        Assert.Equal(["pt-BR", "uk"], options.Normalized());
        Assert.Throws<ArgumentException>(new ChallengeOptions { Locales = { "not a locale" } }.Validate);
    }

    [Fact]
    public void The_locale_cap_counts_the_default_locale_so_49_configured_locales_are_the_most_allowed()
    {
        var locales = Enumerable.Range(0, ChallengeValidator.MaxLocales).Select(i => $"{(char)('a' + i / 26)}{(char)('a' + i % 26)}").ToList();

        var allowed = new ChallengeOptions();
        foreach (var locale in locales.Take(ChallengeValidator.MaxLocales - 1))
        {
            allowed.Locales.Add(locale);
        }

        allowed.Validate();

        var tooMany = new ChallengeOptions();
        foreach (var locale in locales)
        {
            tooMany.Locales.Add(locale);
        }

        var error = Assert.Throws<ArgumentException>(tooMany.Validate);
        Assert.Contains("got 50.", error.Message, StringComparison.Ordinal);
        Assert.Contains("at most 49", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_fallback_fills_only_a_missing_or_blank_text_of_a_configured_locale()
    {
        var day = new ChallengeDay(
            new Dictionary<string, string> { ["en"] = "L", ["uk"] = " ", ["fr"] = "F" },
            ChallengeFixtures.Text("A", "Б"),
            ChallengeFixtures.Text("C"));

        var filled = ChallengeValidator.WithFallback([day], "en", ["uk", "de"])[0];

        Assert.Equal(("L", "L", "F"), (filled.Lesson["uk"], filled.Lesson["de"], filled.Lesson["fr"]));
        Assert.Equal(("Б", "A"), (filled.MicroAction["uk"], filled.MicroAction["de"]));
    }

    [Fact]
    public void A_snapshot_survives_a_JSON_round_trip_with_every_locale_and_leaves_out_a_missing_art_key()
    {
        var snapshot = ChallengeFixtures.Snapshot(ChallengeFixtures.Day(), ChallengeFixtures.Translated("pt-BR-art"));

        var json = ChallengeJson.Write(snapshot);
        var back = ChallengeJson.ReadSnapshot(json);

        Assert.Equal(2, back.Days.Count);
        Assert.Equal("Урок", back.Days[1].Lesson["uk"]);
        Assert.Equal("pt-BR-art", back.Days[1].ArtKey);
        Assert.Null(back.Days[0].ArtKey);
        Assert.Single(back.Days[0].Lesson);
        Assert.Contains("\"schemaVersion\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"microAction\"", json, StringComparison.Ordinal);
        Assert.Single(JsonDocument.Parse(json).RootElement.GetProperty("days").EnumerateArray(), d => !d.TryGetProperty("artKey", out _));
    }

    [Fact]
    public void A_locale_tag_keeps_its_case_in_the_JSON()
    {
        var day = new ChallengeDay(new Dictionary<string, string> { ["pt-BR"] = "x" }, ChallengeFixtures.Text("a"), ChallengeFixtures.Text("c"));

        var back = ChallengeJson.Read<ChallengeDayPayload>(ChallengeJson.Write(new ChallengeDayPayload(day.Lesson, day.MicroAction, day.Cheer)));

        Assert.True(back.Lesson.ContainsKey("pt-BR"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"schemaVersion\":1}")]
    [InlineData("{\"schemaVersion\":2,\"programKey\":\"k\",\"title\":\"t\",\"defaultLocale\":\"en\",\"version\":1,\"days\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"programKey\":\"k\",\"title\":\"t\",\"defaultLocale\":\"en\",\"version\":1,\"days\":[{\"lesson\":{}}]}")]
    [InlineData("not json")]
    public void A_snapshot_of_a_wrong_shape_or_version_is_refused_with_a_clear_error(string json)
    {
        Assert.Throws<InvalidDataException>(() => ChallengeJson.ReadSnapshot(json));
    }

    [Fact]
    public void Reading_an_empty_document_fails() =>
        Assert.Throws<JsonException>(() => ChallengeJson.Read<ChallengeSnapshot>("null"));

    [Fact]
    public void Challenge_exceptions_carry_the_kind_and_the_problems()
    {
        var error = new ChallengeException(ChallengeError.Invalid, ["one", "two"]);

        Assert.Equal(ChallengeError.Invalid, error.Kind);
        Assert.Equal("one two", error.Message);
        Assert.Equal(2, error.Problems.Count);
    }

    [Fact]
    public void The_states_are_draft_and_published() =>
        Assert.Equal(("draft", "published"), (AdminChallengeProgram.DraftState, AdminChallengeProgram.PublishedState));
}
