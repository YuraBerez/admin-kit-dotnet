using AdminKit.Quiz.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Quiz.Tests;

public sealed class QuizListPageTests : QuizPageContext
{
    public QuizListPageTests()
        : base(QuizPermissions.View, QuizPermissions.Manage)
    {
    }

    private IRenderedComponent<QuizListPage> Render()
    {
        var page = RenderPage<QuizListPage>();
        page.WaitForAssertion(() => Assert.DoesNotContain("adminkit-state-loading", page.Markup, StringComparison.Ordinal));
        return page;
    }

    private static string Rows(IRenderedComponent<QuizListPage> page) =>
        string.Join("|", page.FindAll("tbody tr").Select(r => r.QuerySelector("th")!.TextContent.Trim()));

    [Fact]
    public void The_list_shows_title_key_and_status_of_each_quiz()
    {
        Store.Seed("onboarding", "Onboarding", QuizFixtures.Info());
        var live = Store.Seed("survey", "Survey", QuizFixtures.Info());
        Store.Publish(live);

        var page = Render();

        Assert.Equal("Onboarding|Survey", Rows(page));
        var rows = page.FindAll("tbody tr");
        Assert.Contains("Draft", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("onboarding", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Published v1", rows[1].TextContent, StringComparison.Ordinal);
        Assert.EndsWith("adminkit_quiz/" + live.Id.ToString("D"), rows[1].QuerySelector("a")!.GetAttribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unpublished_quiz_that_was_published_before_says_so()
    {
        var quiz = Store.Seed("old", "Old", QuizFixtures.Info());
        Store.Publish(quiz);
        Store.Unpublish(quiz);

        var page = Render();

        Assert.Contains("Draft (unpublished)", page.Find("tbody tr").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_list_says_so()
    {
        var page = Render();

        Assert.Contains("No quizzes yet.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failing_store_shows_the_error_state_not_a_crash()
    {
        Store.FailNext = new InvalidOperationException("secret-store-detail");

        var page = RenderPage<QuizListPage>();

        page.WaitForAssertion(() => Assert.Contains("adminkit-state-error", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("secret-store-detail", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_makes_a_draft_and_opens_its_editor()
    {
        var page = Render();

        page.Find("[data-action='create']").Click();
        page.Find(".adminkit-quiz-new-title input").Input("Welcome flow");
        page.Find(".adminkit-quiz-new-key input").Input("welcome");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        var created = Store.All.Single();
        Assert.Equal("welcome", created.Key);
        Assert.EndsWith("adminkit_quiz/" + created.Id.ToString("D"), Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
        Assert.Contains(Audit.Entries, e => e.Entry.Action == "adminkit_quiz.create");
    }

    [Fact]
    public void Create_is_disabled_with_a_reason_until_title_and_key_are_set()
    {
        var page = Render();

        page.Find("[data-action='create']").Click();

        Assert.True(page.Find(".adminkit-form-actions .adminkit-button-primary").HasAttribute("disabled"));
        Assert.Contains("Enter a title and a key first.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_or_taken_key_is_text_on_the_page()
    {
        Store.Seed("welcome", "Welcome");
        var page = Render();
        page.Find("[data-action='create']").Click();
        page.Find(".adminkit-quiz-new-title input").Input("Again");

        page.Find(".adminkit-quiz-new-key input").Input("Bad Key!");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();
        Assert.Contains("lowercase letters", page.Find(".adminkit-quiz-error").TextContent, StringComparison.Ordinal);

        page.Find(".adminkit-quiz-new-key input").Input("welcome");
        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();
        Assert.Contains("already exists", page.Find(".adminkit-quiz-error").TextContent, StringComparison.Ordinal);
        Assert.Single(Store.All);
    }

    [Fact]
    public void Cancel_closes_the_create_form()
    {
        var page = Render();
        page.Find("[data-action='create']").Click();

        page.Find(".adminkit-form-actions .adminkit-button-quiet").Click();

        Assert.Empty(page.FindAll(".adminkit-quiz-create"));
    }

    [Fact]
    public void Delete_asks_first_and_removes_a_never_published_draft()
    {
        Store.Seed("draft", "Draft");
        var page = Render();

        page.Find("[data-action='delete']").Click();
        Answer(confirm: false);
        Assert.Single(Store.All);

        page.Find("[data-action='delete']").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Empty(Store.All));
        page.WaitForAssertion(() => Assert.Contains("No quizzes yet.", page.Markup, StringComparison.Ordinal));
        Assert.Contains(Audit.Entries, e => e.Entry.Action == "adminkit_quiz.delete" && e.Outcome == AdminAuditOutcome.Succeeded);
    }

    [Fact]
    public void Delete_is_disabled_with_a_reason_for_a_quiz_that_was_published()
    {
        var quiz = Store.Seed("live", "Live", QuizFixtures.Info());
        Store.Publish(quiz);

        var page = Render();

        var button = page.Find("[data-action='delete']");
        Assert.True(button.HasAttribute("disabled"));
        var reason = page.Find("#" + button.GetAttribute("aria-describedby"));
        Assert.Contains("cannot be deleted", reason.TextContent, StringComparison.Ordinal);
        Assert.Equal("Delete Live", button.GetAttribute("aria-label"));
    }

    [Fact]
    public void A_delete_that_the_store_refuses_shows_the_reason()
    {
        var quiz = Store.Seed("race", "Race", QuizFixtures.Info());
        var page = Render();
        Store.Publish(quiz);

        page.Find("[data-action='delete']").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("changed", page.Find(".adminkit-quiz-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void A_viewer_sees_the_quizzes_but_no_create_or_delete()
    {
        Access.Granted.Remove(QuizPermissions.Manage);
        Store.Seed("draft", "Draft");

        var page = Render();

        Assert.Empty(page.FindAll("[data-action='create']"));
        Assert.Empty(page.FindAll("[data-action='delete']"));
        Assert.Equal("Open", page.Find("[data-action='open']").TextContent.Trim());
    }

    [Fact]
    public void The_search_finds_a_quiz_by_key()
    {
        Store.Seed("alpha", "First");
        Store.Seed("beta", "Second");
        var page = Render();

        page.Find(".adminkit-datatable-toolbar input").Input("bet");

        page.WaitForAssertion(() => Assert.Equal("Second", Rows(page)), TimeSpan.FromSeconds(3));
    }
}
