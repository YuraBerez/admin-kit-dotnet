using AdminKit.Accounts;
using AdminKit.Shell;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Accounts;

public sealed class AdminSessionPagesTests : ShellTestContext
{
    private readonly FakeSessionService _sessions = new();
    private readonly IRenderedComponent<MudDialogProvider> _dialogs;
    private readonly Guid _current = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    // The registered sections; the provider is locked after the first render, so a test fills the list.
    private readonly List<AdminSessionsSection> _sections = [];

    public AdminSessionPagesTests()
    {
        Services.AddSingleton<IAdminSessionService>(_sessions);
        Services.AddSingleton<IEnumerable<AdminSessionsSection>>(_ => _sections);
        var now = Time.GetUtcNow();
        _sessions.Sessions.Add(new AdminSessionSummary(_current, "Chrome on macOS", "203.0.113.0", now, now, IsCurrent: true));
        _sessions.Sessions.Add(new AdminSessionSummary(_other, "Firefox on Windows", null, now, now, IsCurrent: false));
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
    }

    [Fact]
    public void The_own_page_lists_the_sessions_and_marks_the_current_one_without_an_end_button()
    {
        var page = Render<SessionsPage>();

        var rows = page.WaitForElements("tbody tr");
        Assert.Equal(2, rows.Count);
        Assert.Contains("This session", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Empty(rows[0].QuerySelectorAll("[data-session-button=end]"));
        Assert.Single(rows[1].QuerySelectorAll("[data-session-button=end]"));
        Assert.Contains("—", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Equal(["list "], _sessions.Calls);
        Assert.Contains("End all other sessions", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Ending_a_session_asks_first_and_cancel_changes_nothing()
    {
        var page = Render<SessionsPage>();

        page.WaitForElement("[data-session-button=end]").Click();
        Assert.Contains("End this session?", _dialogs.Markup, StringComparison.Ordinal);
        _dialogs.Find(".adminkit-button-quiet").Click();

        Assert.DoesNotContain(_sessions.Calls, c => c.StartsWith("revoke", StringComparison.Ordinal));
    }

    [Fact]
    public void Confirming_ends_the_session_and_reads_the_list_again()
    {
        var page = Render<SessionsPage>();

        page.WaitForElement("[data-session-button=end]").Click();
        _dialogs.Find(".adminkit-button-danger").Click();

        page.WaitForAssertion(() => Assert.Equal(["list ", $"revoke {_other}", "list "], _sessions.Calls));
    }

    [Fact]
    public void End_all_asks_first_then_ends_the_other_sessions()
    {
        var page = Render<SessionsPage>();

        page.WaitForAssertion(() => Assert.False(page.Find("[data-session-button=end-all]").HasAttribute("disabled")));
        page.Find("[data-session-button=end-all]").Click();
        Assert.Contains("End all sessions?", _dialogs.Markup, StringComparison.Ordinal);
        _dialogs.Find(".adminkit-button-danger").Click();

        page.WaitForAssertion(() => Assert.Contains("revoke-all ", _sessions.Calls));
    }

    [Fact]
    public void A_rule_error_shows_its_text()
    {
        var page = Render<SessionsPage>();
        _sessions.NextError = new AdminAccountException(AdminAccountError.SessionNotFound, "gone");

        page.WaitForElement("[data-session-button=end]").Click();
        _dialogs.Find(".adminkit-button-danger").Click();

        page.WaitForAssertion(() => Assert.Contains("This session has already ended.", page.Find(".adminkit-session-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void The_page_of_another_admin_reads_that_admin_and_offers_end_all()
    {
        var admin = Guid.NewGuid();
        _sessions.Sessions.RemoveAll(s => s.IsCurrent);

        var page = Render<AdminSessionsPage>(p => p.Add(c => c.Id, admin));
        page.WaitForAssertion(() => Assert.False(page.Find("[data-session-button=end-all]").HasAttribute("disabled")));

        page.WaitForAssertion(() => Assert.Equal([$"list {admin}"], _sessions.Calls));
        Assert.Contains("End all sessions", page.Find("[data-session-button=end-all]").TextContent, StringComparison.Ordinal);
        page.Find("[data-session-button=end-all]").Click();
        _dialogs.Find(".adminkit-button-danger").Click();
        page.WaitForAssertion(() => Assert.Contains($"revoke-all {admin}", _sessions.Calls));
    }

    [Fact]
    public void An_empty_list_says_so_and_has_nothing_to_end()
    {
        _sessions.Sessions.Clear();

        var page = Render<SessionsPage>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".adminkit-state-empty")));
        Assert.True(page.Find("[data-session-button=end-all]").HasAttribute("disabled"));
    }

    [Fact]
    public void Without_a_section_the_pages_render_only_the_session_table()
    {
        var own = Render<SessionsPage>();
        var other = Render<AdminSessionsPage>(p => p.Add(c => c.Id, Guid.NewGuid()));

        own.WaitForElements("tbody tr");
        Assert.Empty(own.FindAll("[data-test-section]"));
        Assert.Empty(other.FindAll("[data-test-section]"));
    }

    [Fact]
    public void The_registered_sections_render_after_the_table_in_order_with_the_admin_ID()
    {
        _sections.Add(new AdminSessionsSection(typeof(SecondSection), 2));
        _sections.Add(new AdminSessionsSection(typeof(FirstSection), 1));
        var admin = Guid.NewGuid();

        var own = Render<SessionsPage>();
        var other = Render<AdminSessionsPage>(p => p.Add(c => c.Id, admin));

        own.WaitForElements("tbody tr");
        Assert.Equal(["first:none", "second:none"], own.FindAll("[data-test-section]").Select(e => e.TextContent));
        Assert.Equal([$"first:{admin}", $"second:{admin}"], other.FindAll("[data-test-section]").Select(e => e.TextContent));
        Assert.True(own.Markup.IndexOf("data-test-section", StringComparison.Ordinal) > own.Markup.IndexOf("<table", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(typeof(string))]
    [InlineData(typeof(NoAdminIdSection))]
    [InlineData(typeof(WrongTypeSection))]
    [InlineData(typeof(NotAParameterSection))]
    public void A_section_without_a_component_and_its_AdminId_parameter_fails_the_start(Type component)
    {
        var error = Assert.Single(AdminSessionsSection.Validate([new AdminSessionsSection(component, 0)]));

        Assert.Contains("[Parameter] public Guid? AdminId", error, StringComparison.Ordinal);
        Assert.Empty(AdminSessionsSection.Validate([new AdminSessionsSection(typeof(FirstSection), 0)]));
    }

    public abstract class TestSection : ComponentBase
    {
        [Parameter]
        public Guid? AdminId { get; set; }

        protected abstract string Name { get; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "p");
            builder.AddAttribute(1, "data-test-section", Name);
            builder.AddContent(2, $"{Name}:{AdminId?.ToString() ?? "none"}");
            builder.CloseElement();
        }
    }

    public sealed class FirstSection : TestSection
    {
        protected override string Name => "first";
    }

    public sealed class SecondSection : TestSection
    {
        protected override string Name => "second";
    }

    public sealed class NoAdminIdSection : ComponentBase;

    public sealed class WrongTypeSection : ComponentBase
    {
        [Parameter]
        public Guid AdminId { get; set; }
    }

    public sealed class NotAParameterSection : ComponentBase
    {
        public Guid? AdminId { get; set; }
    }
}
