using AdminKit.Challenges.Pages;

namespace AdminKit.Challenges.Tests;

public sealed class ChallengeListPageTests : ChallengePageContext
{
    public ChallengeListPageTests()
        : base(ChallengePermissions.View, ChallengePermissions.Manage)
    {
    }

    [Fact]
    public void The_list_shows_the_programs_with_a_link_and_the_status_in_kit_components()
    {
        Store.Seed("morning", "Morning", ChallengeFixtures.Day());
        var published = Store.Seed("evening", "Evening", ChallengeFixtures.Day());
        Store.Publish(published);

        var page = RenderPage<ChallengeListPage>();

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.Contains("Published v1", page.Markup, StringComparison.Ordinal);
        Assert.Contains($"adminkit_challenges/{published.Id:D}", page.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-status-chip, .adminkit-chip"));
    }

    [Fact]
    public void Creating_a_program_opens_its_editor_and_a_bad_key_is_shown_as_text()
    {
        var page = RenderPage<ChallengeListPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-action='create']")));
        page.Find("[data-action='create']").Click();

        page.Find(".adminkit-challenges-new-title input").Input("Morning");
        page.Find(".adminkit-challenges-new-key input").Input("Bad Key");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        page.WaitForAssertion(() => Assert.Contains("program key must be", page.Find(".adminkit-challenges-error").TextContent, StringComparison.Ordinal));
        page.Find(".adminkit-challenges-new-key input").Input("morning");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        page.WaitForAssertion(() => Assert.Single(Store.All));
        Assert.Equal("en", Store.All[0].DefaultLocale);
    }

    [Fact]
    public void A_program_that_was_published_cannot_be_deleted_and_says_why()
    {
        var program = Store.Seed("morning", "Morning", ChallengeFixtures.Day());
        Store.Publish(program);

        var page = RenderPage<ChallengeListPage>();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("tbody tr")));
        Assert.True(page.Find("[data-action='delete']").HasAttribute("disabled"));
        Assert.Contains("cannot be deleted", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_a_draft_asks_first()
    {
        Store.Seed("morning", "Morning");
        var page = RenderPage<ChallengeListPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-action='delete']")));

        page.Find("[data-action='delete']").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Empty(Store.All));
    }
}

public sealed class ChallengeListViewerTests : ChallengePageContext
{
    public ChallengeListViewerTests()
        : base(ChallengePermissions.View)
    {
    }

    [Fact]
    public void A_viewer_without_manage_sees_no_create_or_delete()
    {
        Store.Seed("morning", "Morning");

        var page = RenderPage<ChallengeListPage>();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("tbody tr")));
        Assert.Empty(page.FindAll("[data-action='create']"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
        Assert.NotEmpty(page.FindAll("[data-action='open']"));
    }
}
