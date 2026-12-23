using AdminKit.Data;
using AdminKit.Quiz.Pages;
using AngleSharp.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Quiz.Tests;

public sealed class QuizEditorPageTests : QuizPageContext
{
    private QuizSummary _quiz = null!;

    public QuizEditorPageTests()
        : base(QuizPermissions.View, QuizPermissions.Manage)
    {
    }

    private IRenderedComponent<QuizEditorPage> Open(params QuizStep[] steps)
    {
        _quiz = Store.Seed("onboarding", "Onboarding", steps);
        return OpenExisting();
    }

    private IRenderedComponent<QuizEditorPage> OpenExisting()
    {
        var page = RenderPage<QuizEditorPage>(p => p.Add(x => x.Id, _quiz.Id));
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-quiz='status']")));
        return page;
    }

    private static IElement Action(IRenderedComponent<QuizEditorPage> page, string action) => page.Find($"[data-action='{action}']");

    private static string[] StepTitles(IRenderedComponent<QuizEditorPage> page) =>
        [.. page.FindAll(".adminkit-quiz-step-title").Select(t => t.TextContent.Replace("\n", " ").Trim())];

    private static void Type(IRenderedComponent<QuizEditorPage> page, string cssClass, string value) => page.Find($".{cssClass} input, .{cssClass} textarea").Input(value);

    private static void Apply(IRenderedComponent<QuizEditorPage> page) => Action(page, "step-apply").Click();

    private static void Save(IRenderedComponent<QuizEditorPage> page) => page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

    private int FocusCalls() => JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Count;

    private IReadOnlyList<QuizStep> Saved() => Store.GetDraftAsync(_quiz.Id, default).GetAwaiter().GetResult()!.Steps;

    [Fact]
    public void The_editor_lists_the_steps_in_order_with_their_type_and_field_key()
    {
        var page = Open(QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Slider());

        Assert.Equal(["1. Hello", "2. Pick one", "3. How much"], StepTitles(page));
        var rows = page.FindAll(".adminkit-quiz-step");
        Assert.Contains("Info", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Single choice", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("plan", rows[1].QuerySelector(".adminkit-quiz-step-key")!.TextContent, StringComparison.Ordinal);
        Assert.Empty(rows[0].QuerySelectorAll(".adminkit-quiz-step-key"));
        Assert.Contains("Draft: this quiz was never published", page.Find("[data-quiz='status']").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_quiz_shows_the_empty_state()
    {
        _quiz = Store.Seed("a", "A");
        var page = RenderPage<QuizEditorPage>(p => p.Add(x => x.Id, Guid.NewGuid()));

        page.WaitForAssertion(() => Assert.Contains("This quiz does not exist.", page.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void A_failing_store_shows_the_error_state_and_retry_loads_the_quiz()
    {
        _quiz = Store.Seed("a", "A");
        Store.FailNext = new InvalidOperationException("secret-store-detail");
        var page = RenderPage<QuizEditorPage>(p => p.Add(x => x.Id, _quiz.Id));

        page.WaitForAssertion(() => Assert.Contains("Could not load the quiz.", page.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("secret-store-detail", page.Markup, StringComparison.Ordinal);
        page.Find(".adminkit-state-error button").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-quiz='status']")));
    }

    [Fact]
    public void An_info_step_is_added_with_text_and_a_background_and_has_no_field_key()
    {
        var page = Open();

        Action(page, "add-info").Click();
        Assert.Empty(page.FindAll(".adminkit-quiz-field-key"));
        Type(page, "adminkit-quiz-title", "Welcome");
        Type(page, "adminkit-quiz-text", "Hello there");
        Type(page, "adminkit-quiz-background", "https://example.com/bg.png");
        Apply(page);
        Save(page);

        var step = Assert.Single(Saved());
        Assert.Equal((AdminQuizStep.InfoType, null, "Welcome", "Hello there", "https://example.com/bg.png"), (step.Type, step.FieldKey, step.Title, step.Text, step.BackgroundImageUrl));
        Assert.Contains(Audit.Entries, e => e.Entry.Action == "adminkit_quiz.save" && e.Outcome == AdminAuditOutcome.Succeeded);
    }

    [Fact]
    public void A_choice_step_has_options_with_stable_keys_that_can_be_added_and_removed()
    {
        var page = Open();

        Action(page, "add-single").Click();
        Type(page, "adminkit-quiz-title", "Plan?");
        Type(page, "adminkit-quiz-field-key", "plan");
        var options = page.FindAll(".adminkit-quiz-option");
        Assert.Equal(2, options.Count);
        Assert.Equal("option-1", options[0].QuerySelector(".adminkit-quiz-option-key input")!.GetAttribute("value"));
        options[0].QuerySelector(".adminkit-quiz-option-key input")!.Input("free");
        options[0].QuerySelector(".adminkit-quiz-option-label input")!.Input("Free");
        options[1].QuerySelector(".adminkit-quiz-option-key input")!.Input("pro");
        options[1].QuerySelector(".adminkit-quiz-option-label input")!.Input("Pro");
        Action(page, "option-add").Click();
        Assert.Equal(3, page.FindAll(".adminkit-quiz-option").Count);
        Assert.Equal("Remove option 3", page.FindAll("[data-action='option-remove']")[2].GetAttribute("aria-label"));
        page.FindAll("[data-action='option-remove']")[2].Click();
        Apply(page);
        Save(page);

        var step = Assert.Single(Saved());
        Assert.Equal([("free", "Free"), ("pro", "Pro")], step.Options!.Select(o => (o.Key, o.Label)));
        Assert.Equal("plan", step.FieldKey);
    }

    [Fact]
    public void A_multiple_choice_step_can_be_added()
    {
        var page = Open();

        Action(page, "add-multi").Click();
        Type(page, "adminkit-quiz-title", "Topics?");
        Type(page, "adminkit-quiz-field-key", "topics");
        var options = page.FindAll(".adminkit-quiz-option");
        options[0].QuerySelector(".adminkit-quiz-option-label input")!.Input("A");
        options[1].QuerySelector(".adminkit-quiz-option-label input")!.Input("B");
        Apply(page);

        Assert.Equal(["1. Topics?"], StepTitles(page));
        Assert.Contains("Multiple choice", page.Find(".adminkit-quiz-step").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_slider_step_keeps_its_bounds_step_and_labels()
    {
        var page = Open();

        Action(page, "add-slider").Click();
        Type(page, "adminkit-quiz-title", "How much?");
        Type(page, "adminkit-quiz-field-key", "level");
        Type(page, "adminkit-quiz-slider-min", "1");
        Type(page, "adminkit-quiz-slider-max", "9");
        Type(page, "adminkit-quiz-slider-step", "2");
        Type(page, "adminkit-quiz-slider-min-label", "Low");
        Type(page, "adminkit-quiz-slider-max-label", "High");
        Apply(page);
        Save(page);

        Assert.Equal(new QuizSlider(1, 9, 2, "Low", "High"), Assert.Single(Saved()).Slider);
    }

    [Fact]
    public void A_step_that_breaks_a_rule_stays_in_the_editor_with_the_problems_listed()
    {
        var page = Open(QuizFixtures.Single());

        Action(page, "add-slider").Click();
        Type(page, "adminkit-quiz-title", "How much?");
        Type(page, "adminkit-quiz-field-key", "plan");
        Type(page, "adminkit-quiz-slider-min", "5");
        Type(page, "adminkit-quiz-slider-max", "5");
        Apply(page);

        var problems = page.Find(".adminkit-quiz-step-problems").TextContent;
        Assert.Contains("min below max", problems, StringComparison.Ordinal);
        Assert.Contains("'plan'", problems, StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-quiz-step-editor"));
        Assert.Equal(["1. Pick one"], StepTitles(page));
        Assert.Equal("alert", page.Find(".adminkit-quiz-step-problems").GetAttribute("role"));
    }

    [Fact]
    public void Cancel_leaves_the_draft_as_it_was()
    {
        var page = Open(QuizFixtures.Info());

        Action(page, "edit").Click();
        Type(page, "adminkit-quiz-title", "Changed");
        Action(page, "step-cancel").Click();

        Assert.Equal(["1. Hello"], StepTitles(page));
        Assert.Empty(page.FindAll(".adminkit-quiz-step-editor"));
    }

    [Fact]
    public void Editing_a_step_replaces_it_in_place()
    {
        var page = Open(QuizFixtures.Info("One"), QuizFixtures.Single());

        page.FindAll("[data-action='edit']")[1].Click();
        Assert.Equal("plan", page.Find(".adminkit-quiz-field-key input").GetAttribute("value"));
        Type(page, "adminkit-quiz-title", "Which plan?");
        Apply(page);
        Save(page);

        Assert.Equal(["Hello", "Which plan?"], Saved().Select(s => s.Title));
    }

    [Fact]
    public void Steps_move_up_and_down_and_the_ends_are_disabled()
    {
        var page = Open(QuizFixtures.Info(), QuizFixtures.Single(), QuizFixtures.Multi());

        Assert.True(page.FindAll("[data-action='up']")[0].HasAttribute("disabled"));
        Assert.True(page.FindAll("[data-action='down']")[2].HasAttribute("disabled"));
        page.FindAll("[data-action='down']")[0].Click();
        Assert.Equal(["1. Pick one", "2. Hello", "3. Pick some"], StepTitles(page));
        page.FindAll("[data-action='up']")[2].Click();
        Assert.Equal(["1. Pick one", "2. Pick some", "3. Hello"], StepTitles(page));
        Assert.Contains("moved to position 2 of 3", page.Find("[data-quiz='live']").TextContent, StringComparison.Ordinal);
        Save(page);

        Assert.Equal(["Pick one", "Pick some", "Hello"], Saved().Select(s => s.Title));
    }

    [Fact]
    public void Every_step_action_names_its_step_for_a_screen_reader()
    {
        var page = Open(QuizFixtures.Info(), QuizFixtures.Single());

        Assert.Equal(
            ["Edit step 2: Pick one", "Move up step 2: Pick one", "Move down step 2: Pick one", "Delete step 2: Pick one"],
            page.FindAll(".adminkit-quiz-step")[1].QuerySelectorAll("button").Select(b => b.GetAttribute("aria-label")));
    }

    [Fact]
    public void Deleting_a_step_asks_first_and_removes_it_from_the_draft_on_save()
    {
        var page = Open(QuizFixtures.Info(), QuizFixtures.Single());

        page.FindAll("[data-action='delete']")[0].Click();
        Answer(confirm: false);
        Assert.Equal(2, page.FindAll(".adminkit-quiz-step").Count);
        page.FindAll("[data-action='delete']")[0].Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Equal(["1. Pick one"], StepTitles(page)));
        Assert.Equal(2, Saved().Count);
        Save(page);
        Assert.Equal(["Pick one"], Saved().Select(s => s.Title));
    }

    [Fact]
    public void While_a_step_is_edited_the_other_actions_are_disabled_with_a_reason()
    {
        var page = Open(QuizFixtures.Info());

        Action(page, "edit").Click();

        Assert.True(page.Find(".adminkit-quiz-step [data-action='edit']").HasAttribute("disabled"));
        Assert.True(Action(page, "publish").HasAttribute("disabled"));
        Assert.Contains("Apply or cancel the step you are editing first.", page.Find("[data-quiz='publish-reason']").TextContent, StringComparison.Ordinal);
        Assert.Equal("quiz-publish-reason", Action(page, "publish").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Save_is_disabled_until_something_changes_and_the_title_can_be_changed()
    {
        var page = Open(QuizFixtures.Info());
        Assert.True(page.Find(".adminkit-form-actions .adminkit-button-primary").HasAttribute("disabled"));
        Assert.Contains("There are no changes to save.", page.Markup, StringComparison.Ordinal);

        Type(page, "adminkit-quiz-title-field", "Renamed");
        Save(page);

        Assert.Equal("Renamed", Store.All.Single().Title);
        Assert.True(page.Find(".adminkit-form-actions .adminkit-button-primary").HasAttribute("disabled"));
    }

    [Fact]
    public void Publish_needs_a_saved_draft_with_a_step()
    {
        var page = Open();
        Assert.True(Action(page, "publish").HasAttribute("disabled"));
        Assert.Contains("Add at least one step", page.Find("[data-quiz='publish-reason']").TextContent, StringComparison.Ordinal);

        Action(page, "add-info").Click();
        Type(page, "adminkit-quiz-title", "Welcome");
        Type(page, "adminkit-quiz-text", "Hello");
        Apply(page);

        Assert.Contains("Save the draft first", page.Find("[data-quiz='publish-reason']").TextContent, StringComparison.Ordinal);
        Assert.True(Action(page, "publish").HasAttribute("disabled"));
        Save(page);
        Assert.False(Action(page, "publish").HasAttribute("disabled"));
        Assert.Empty(page.FindAll("[data-quiz='publish-reason']"));
    }

    [Fact]
    public void Publish_confirms_then_makes_a_snapshot_and_shows_the_live_version()
    {
        var page = Open(QuizFixtures.Info());

        Action(page, "publish").Click();
        Answer(confirm: false);
        Assert.Empty(Store.Snapshots);

        Action(page, "publish").Click();
        Assert.Contains("Earlier versions are kept", DialogText(), StringComparison.Ordinal);
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("version 1 is live", page.Find("[data-quiz='status']").TextContent, StringComparison.Ordinal));
        Assert.Single(Store.Snapshots);
        Assert.Equal("Publish a new version", Action(page, "publish").TextContent.Trim());
        Assert.NotEmpty(page.FindAll("[data-action='unpublish']"));
        Assert.Contains(Audit.Entries, e => e.Entry.Action == "adminkit_quiz.publish" && e.Outcome == AdminAuditOutcome.Succeeded);
    }

    [Fact]
    public void Editing_the_draft_of_a_published_quiz_never_changes_the_snapshot()
    {
        var page = Open(QuizFixtures.Info());
        Action(page, "publish").Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.Single(Store.Snapshots));
        var before = QuizJson.Write(Store.Snapshots[0].Snapshot);

        Action(page, "edit").Click();
        Type(page, "adminkit-quiz-title", "Edited");
        Apply(page);
        Action(page, "add-single").Click();
        Type(page, "adminkit-quiz-title", "Plan?");
        Type(page, "adminkit-quiz-field-key", "plan");
        page.FindAll(".adminkit-quiz-option-label input")[0].Input("A");
        page.FindAll(".adminkit-quiz-option-label input")[1].Input("B");
        Apply(page);
        Save(page);

        Assert.Equal(2, Saved().Count);
        Assert.Equal(before, QuizJson.Write(Store.Snapshots[0].Snapshot));
        Assert.Single(Store.Snapshots);
        Assert.Contains("version 1 is live", page.Find("[data-quiz='status']").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void Unpublish_confirms_and_the_quiz_is_a_draft_again()
    {
        var page = Open(QuizFixtures.Info());
        Action(page, "publish").Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-action='unpublish']")));

        Action(page, "unpublish").Click();
        Answer(confirm: false);
        Assert.Equal(AdminQuiz.PublishedState, Store.All.Single().State);
        Action(page, "unpublish").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("no longer served", page.Find("[data-quiz='status']").TextContent, StringComparison.Ordinal));
        Assert.Equal(AdminQuiz.DraftState, Store.All.Single().State);
        Assert.Single(Store.Snapshots);
        Assert.Empty(page.FindAll("[data-action='unpublish']"));
    }

    [Fact]
    public void A_change_by_another_admin_is_an_error_with_a_reload_not_a_crash()
    {
        var page = Open(QuizFixtures.Info());
        Type(page, "adminkit-quiz-title-field", "Mine");
        Store.ChangeUnderneath = true;

        Save(page);

        var error = page.Find("[data-quiz='error']");
        Assert.Contains("changed", error.TextContent, StringComparison.Ordinal);
        Assert.Equal("Onboarding", Store.All.Single().Title);
        Action(page, "reload").Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-quiz='error']")));
        Assert.Equal("Onboarding", page.Find(".adminkit-quiz-title-field input").GetAttribute("value"));
    }

    [Fact]
    public void A_publish_over_a_change_by_another_admin_is_an_error_with_a_reload()
    {
        var page = Open(QuizFixtures.Info());
        Store.ChangeUnderneath = true;

        Action(page, "publish").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("changed", page.Find("[data-quiz='error']").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(page.FindAll("[data-action='reload']"));
        Assert.Empty(Store.Snapshots);
        Assert.Equal(AdminQuiz.DraftState, Store.All.Single().State);
    }

    [Fact]
    public void An_unpublish_over_a_change_by_another_admin_is_an_error_with_a_reload()
    {
        var page = Open(QuizFixtures.Info());
        Action(page, "publish").Click();
        Answer(confirm: true);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-action='unpublish']")));
        Store.ChangeUnderneath = true;

        Action(page, "unpublish").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("changed", page.Find("[data-quiz='error']").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(page.FindAll("[data-action='reload']"));
        Assert.Single(Store.Snapshots);
        Assert.Equal(AdminQuiz.PublishedState, Store.All.Single().State);
    }

    [Fact]
    public void A_store_failure_is_text_on_the_page_and_the_unsaved_draft_is_kept()
    {
        var page = Open(QuizFixtures.Info());
        Type(page, "adminkit-quiz-title-field", "Mine");
        Store.FailNext = new InvalidOperationException("database is down");

        Save(page);

        var error = page.Find("[data-quiz='error']");
        Assert.DoesNotContain("database is down", error.TextContent, StringComparison.Ordinal);
        Assert.Contains("draft is kept", error.TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[data-action='reload']"));
        Assert.Equal("Mine", page.Find(".adminkit-quiz-title-field input").GetAttribute("value"));
        Save(page);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-quiz='error']")));
        Assert.Equal("Mine", Store.All.Single().Title);
    }

    [Fact]
    public void Two_options_with_the_same_key_are_listed_as_a_problem_and_the_step_is_not_added()
    {
        var page = Open();

        Action(page, "add-single").Click();
        Type(page, "adminkit-quiz-title", "Pick one");
        Type(page, "adminkit-quiz-field-key", "plan");
        page.FindAll(".adminkit-quiz-option-key input")[1].Input("option-1");
        Apply(page);

        Assert.NotEmpty(page.Find(".adminkit-quiz-step-problems").TextContent);
        Assert.Contains("option-1", page.Find(".adminkit-quiz-step-problems").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-quiz-step-editor"));
        Assert.Empty(StepTitles(page));
    }

    [Fact]
    public void An_option_key_with_a_bad_shape_is_listed_as_a_problem()
    {
        var page = Open();

        Action(page, "add-single").Click();
        Type(page, "adminkit-quiz-title", "Pick one");
        Type(page, "adminkit-quiz-field-key", "plan");
        page.FindAll(".adminkit-quiz-option-key input")[0].Input("Bad Key!");
        Apply(page);

        Assert.Contains("an option key must be", page.Find(".adminkit-quiz-step-problems").TextContent, StringComparison.Ordinal);
        Assert.Empty(StepTitles(page));
    }

    [Fact]
    public void A_cleared_slider_number_is_named_in_the_problems_and_not_taken_for_zero()
    {
        var page = Open();

        Action(page, "add-slider").Click();
        Type(page, "adminkit-quiz-title", "How much?");
        Type(page, "adminkit-quiz-field-key", "level");
        Type(page, "adminkit-quiz-slider-min", string.Empty);
        Apply(page);

        var problems = page.Find(".adminkit-quiz-step-problems").TextContent;
        Assert.Contains("Slider min: enter a whole number", problems, StringComparison.Ordinal);
        Assert.DoesNotContain("below", problems, StringComparison.Ordinal);
        Assert.Empty(StepTitles(page));
    }

    [Fact]
    public void Adding_and_removing_an_option_is_announced_and_the_focus_moves_to_a_key_field()
    {
        var page = Open();
        Action(page, "add-single").Click();
        var focused = FocusCalls();

        Action(page, "option-add").Click();
        Assert.Contains("Option 3 added", page.Find("[data-quiz='live']").TextContent, StringComparison.Ordinal);
        Assert.Equal(3, page.FindAll(".adminkit-quiz-option").Count);
        Assert.Equal(focused + 1, FocusCalls());

        page.FindAll("[data-action='option-remove']")[2].Click();
        Assert.Contains("Option 3 removed", page.Find("[data-quiz='live']").TextContent, StringComparison.Ordinal);
        Assert.Equal(2, page.FindAll(".adminkit-quiz-option").Count);
        Assert.Equal(focused + 2, FocusCalls());
    }

    [Fact]
    public void A_viewer_sees_the_steps_but_no_editing_controls()
    {
        Access.Granted.Remove(QuizPermissions.Manage);

        var page = Open(QuizFixtures.Info(), QuizFixtures.Single());

        Assert.Equal(2, page.FindAll(".adminkit-quiz-step").Count);
        Assert.Empty(page.FindAll("[data-action='edit']"));
        Assert.Empty(page.FindAll("[data-action='publish']"));
        Assert.Empty(page.FindAll("[data-action='add-info']"));
        Assert.Empty(page.FindAll(".adminkit-form-actions"));
        Assert.NotNull(page.Find(".adminkit-quiz-title-field input").GetAttribute("readonly"));
    }

    [Fact]
    public void Leaving_with_unsaved_changes_asks_first()
    {
        var page = Open(QuizFixtures.Info());
        Type(page, "adminkit-quiz-title-field", "Renamed");
        var navigation = Services.GetRequiredService<NavigationManager>();

        navigation.NavigateTo("adminkit_quiz");
        Answer(confirm: false);

        Assert.DoesNotContain("/adminkit_quiz?", navigation.Uri + "?", StringComparison.Ordinal);
        Assert.NotEmpty(page.FindAll(".adminkit-quiz-title-field"));
    }

    [Fact]
    public void The_add_buttons_stop_at_the_step_limit()
    {
        var steps = Enumerable.Range(0, QuizValidator.MaxSteps).Select(i => QuizFixtures.Info($"t{i}")).ToArray();

        var page = Open(steps);

        Assert.All(page.FindAll("[data-action^='add-']"), b => Assert.True(b.HasAttribute("disabled")));
    }
}
