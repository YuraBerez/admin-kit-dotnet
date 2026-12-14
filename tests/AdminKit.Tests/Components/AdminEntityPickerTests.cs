using AdminKit.Authorization;
using AdminKit.Components;
using AdminKit.Tests.Shell;
using AdminKit.Tests.Users;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Components;

public sealed class AdminEntityPickerTests : ShellTestContext
{
    private readonly List<AdminPickerRequest> _requests = [];

    private static AdminPickerPage Page(string prefix, int count, bool more = false) =>
        new([.. Enumerable.Range(1, count).Select(i => new AdminPickerItem($"{prefix}{i}", $"{prefix} {i}"))], more);

    private IRenderedComponent<AdminEntityPicker> Picker(Func<AdminPickerRequest, CancellationToken, Task<AdminPickerPage>>? search = null, string? value = null, string? text = null) =>
        Render<AdminEntityPicker>(p => p
            .Add(x => x.Label, "Category")
            .Add(x => x.Value, value)
            .Add(x => x.SelectedText, text)
            .Add(x => x.Search, search ?? ((request, _) =>
            {
                _requests.Add(request);
                return Task.FromResult(Page("Item", 3));
            })));

    private static async Task Open(IRenderedComponent<AdminEntityPicker> picker) => await picker.Find("input").FocusAsync(new());

    private static async Task Key(IRenderedComponent<AdminEntityPicker> picker, string key) => await picker.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = key });

    [Fact]
    public async Task The_input_follows_the_combobox_pattern_with_a_listbox_options_and_a_live_region()
    {
        var picker = Picker();
        Assert.Equal("combobox", picker.Find("input").GetAttribute("role"));
        Assert.Equal("false", picker.Find("input").GetAttribute("aria-expanded"));
        Assert.Equal("list", picker.Find("input").GetAttribute("aria-autocomplete"));
        Assert.Equal("Category", picker.Find("label").TextContent);

        await Open(picker);

        var listbox = picker.Find("ul[role=listbox]");
        Assert.Equal("true", picker.Find("input").GetAttribute("aria-expanded"));
        Assert.Equal(listbox.Id, picker.Find("input").GetAttribute("aria-controls"));
        Assert.Equal(3, picker.FindAll("li[role=option]").Count);
        Assert.All(picker.FindAll("li[role=option]"), o => Assert.Equal("false", o.GetAttribute("aria-selected")));
        Assert.Equal("3 results shown", picker.Find("[role=status]").TextContent);
        Assert.Equal("polite", picker.Find("[role=status]").GetAttribute("aria-live"));
    }

    [Fact]
    public async Task Opening_asks_for_the_first_page_with_no_text_and_typing_asks_after_the_delay_with_the_text()
    {
        var picker = Picker();
        await Open(picker);
        Assert.Equal(new AdminPickerRequest { Text = null, Skip = 0, Take = 10 }.Take, Assert.Single(_requests).Take);
        Assert.Null(_requests[0].Text);
        Assert.Equal(0, _requests[0].Skip);

        var typing = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "  cha " });
        Assert.Single(_requests);
        Time.Advance(TimeSpan.FromMilliseconds(300));
        await typing;

        Assert.Equal(2, _requests.Count);
        Assert.Equal("cha", _requests[1].Text);
        Assert.Equal(0, _requests[1].Skip);
    }

    [Fact]
    public async Task A_second_keystroke_inside_the_delay_sends_one_request()
    {
        var picker = Picker();
        await Open(picker);
        _requests.Clear();

        var first = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "c" });
        Time.Advance(TimeSpan.FromMilliseconds(100));
        var second = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "ch" });
        Time.Advance(TimeSpan.FromMilliseconds(300));
        await Task.WhenAll(first, second);

        Assert.Equal("ch", Assert.Single(_requests).Text);
    }

    [Fact]
    public async Task The_result_of_an_older_request_is_dropped_and_its_token_is_cancelled()
    {
        var first = new TaskCompletionSource<AdminPickerPage>();
        var second = new TaskCompletionSource<AdminPickerPage>();
        var tokens = new List<CancellationToken>();
        var picker = Picker((request, token) =>
        {
            tokens.Add(token);
            return tokens.Count == 1 ? first.Task : second.Task;
        });

        // The handler of the focus waits for the first result, so it is not awaited here.
        var opening = picker.Find("input").FocusAsync(new());
        var typing = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "x" });
        Time.Advance(TimeSpan.FromMilliseconds(300));
        picker.WaitForAssertion(() => Assert.Equal(2, tokens.Count));
        Assert.True(tokens[0].IsCancellationRequested);

        await picker.InvokeAsync(() => second.SetResult(Page("New", 1)));
        await picker.InvokeAsync(() => first.SetResult(Page("Old", 2)));
        await Task.WhenAll(opening, typing);

        Assert.Equal(["New 1"], picker.FindAll("li[role=option] .adminkit-picker-text").Select(o => o.TextContent));
    }

    [Fact]
    public async Task Disposing_while_a_request_runs_cancels_it_and_a_late_result_does_nothing()
    {
        var pending = new TaskCompletionSource<AdminPickerPage>();
        CancellationToken token = default;
        var picker = Picker((_, t) =>
        {
            token = t;
            return pending.Task;
        });
        var opening = picker.Find("input").FocusAsync(new());
        picker.WaitForAssertion(() => Assert.Contains("Loading", picker.Find("ul[role=listbox]").TextContent, StringComparison.Ordinal));

        await DisposeComponentsAsync();
        pending.SetResult(Page("Late", 1));

        Assert.True(token.IsCancellationRequested);
        await opening;
    }

    [Fact]
    public async Task A_row_that_a_second_page_repeats_shows_once()
    {
        // With offset paging a row can move to the next page: the same ID must not give two options (the key is the ID).
        var picker = Picker((request, _) => Task.FromResult(request.Skip == 0 ? Page("A", 10, more: true) : new AdminPickerPage([new AdminPickerItem("A10", "A 10"), new AdminPickerItem("B1", "B 1"), new AdminPickerItem("B1", "B 1")], false)));
        await Open(picker);

        await picker.Find(".adminkit-picker-more").ClickAsync(new());

        Assert.Equal(11, picker.FindAll("li[role=option]").Count);
        Assert.Equal(1, picker.FindAll("li[role=option]").Count(o => o.TextContent == "B 1"));
    }

    [Fact]
    public async Task Show_more_asks_for_the_next_page_after_the_rows_that_it_has()
    {
        var picker = Picker((request, _) =>
        {
            _requests.Add(request);
            return Task.FromResult(request.Skip == 0 ? Page("A", 10, more: true) : Page("B", 4));
        });
        await Open(picker);
        Assert.Equal("Show more", picker.Find(".adminkit-picker-more").TextContent);

        await picker.Find(".adminkit-picker-more").ClickAsync(new());

        Assert.Equal([0, 10], _requests.Select(r => r.Skip));
        Assert.Equal(14, picker.FindAll("li[role=option]").Count);
        Assert.Empty(picker.FindAll(".adminkit-picker-more"));
    }

    [Fact]
    public async Task The_arrow_keys_move_the_active_option_and_enter_selects_it()
    {
        string? chosen = "unset";
        var picker = Render<AdminEntityPicker>(p => p
            .Add(x => x.Label, "Category")
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<string?>(this, v => chosen = v))
            .Add(x => x.Search, (_, _) => Task.FromResult(Page("Item", 3))));
        await Open(picker);
        Assert.Null(picker.Find("input").GetAttribute("aria-activedescendant"));

        await Key(picker, "ArrowDown");
        await Key(picker, "ArrowDown");
        var active = picker.Find("li.adminkit-picker-active");
        Assert.Equal(active.Id, picker.Find("input").GetAttribute("aria-activedescendant"));
        Assert.Equal("Item 2", active.TextContent.Trim());
        await Key(picker, "ArrowUp");
        await Key(picker, "Enter");

        Assert.Equal("Item1", chosen);
        Assert.Equal("Item 1", picker.Find("input").GetAttribute("value"));
        Assert.Equal("false", picker.Find("input").GetAttribute("aria-expanded"));
        Assert.Empty(picker.FindAll("ul[role=listbox]"));
    }

    [Fact]
    public async Task Escape_closes_the_list_and_keeps_the_typed_text_and_tab_leaves()
    {
        var picker = Picker();
        await Open(picker);
        var typing = picker.Find("input").InputAsync(new ChangeEventArgs { Value = "ab" });
        Time.Advance(TimeSpan.FromMilliseconds(300));
        await typing;

        await Key(picker, "Escape");
        Assert.Equal("false", picker.Find("input").GetAttribute("aria-expanded"));
        Assert.Equal("ab", picker.Find("input").GetAttribute("value"));

        await Open(picker);
        await Key(picker, "Tab");
        Assert.Empty(picker.FindAll("ul[role=listbox]"));
    }

    [Fact]
    public async Task A_chosen_value_shows_its_text_and_the_clear_button_sends_null()
    {
        string? chosen = "unset";
        var picker = Render<AdminEntityPicker>(p => p
            .Add(x => x.Label, "Category")
            .Add(x => x.Value, "7")
            .Add(x => x.SelectedText, "Desk lamp")
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<string?>(this, v => chosen = v))
            .Add(x => x.Search, (_, _) => Task.FromResult(Page("Item", 1))));
        Assert.Equal("Desk lamp", picker.Find("input").GetAttribute("value"));

        await picker.Find("button.adminkit-picker-clear").ClickAsync(new());

        Assert.Null(chosen);
        Assert.Equal(string.Empty, picker.Find("input").GetAttribute("value"));
        Assert.Empty(picker.FindAll("button.adminkit-picker-clear"));
        Assert.Equal("Clear selection", Picker(value: "7").Find("button.adminkit-picker-clear").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task A_value_set_by_the_caller_replaces_the_text_and_a_value_without_a_text_shows_the_key()
    {
        var picker = Picker(value: "9");
        Assert.Equal("9", picker.Find("input").GetAttribute("value"));

        picker.Render(p => p.Add(x => x.Value, "7").Add(x => x.SelectedText, "Desk lamp"));
        Assert.Equal("Desk lamp", picker.Find("input").GetAttribute("value"));

        picker.Render(p => p.Add(x => x.Value, null).Add(x => x.SelectedText, null));
        Assert.Equal(string.Empty, picker.Find("input").GetAttribute("value"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_failed_search_shows_a_message_in_the_list_and_the_error_and_helper_texts_are_linked()
    {
        var picker = Render<AdminEntityPicker>(p => p
            .Add(x => x.Label, "Category")
            .Add(x => x.Error, "Pick one.")
            .Add(x => x.Required, true)
            .Add(x => x.Search, (_, _) => throw new InvalidOperationException("boom")));

        await Open(picker);

        Assert.Contains("could not load", picker.Find("ul[role=listbox]").TextContent, StringComparison.Ordinal);
        Assert.Equal("true", picker.Find("input").GetAttribute("aria-invalid"));
        Assert.Equal("true", picker.Find("input").GetAttribute("aria-required"));
        Assert.Equal(picker.Find(".adminkit-picker-message").Id, picker.Find("input").GetAttribute("aria-describedby"));
        Assert.Equal("Pick one.", picker.Find(".adminkit-picker-message").TextContent);
        Assert.Equal("alert", picker.Find(".adminkit-picker-message").GetAttribute("role"));
    }

    [Fact]
    public async Task No_rows_shows_no_results_and_a_disabled_picker_does_not_open()
    {
        var picker = Picker((_, _) => Task.FromResult(new AdminPickerPage([], hasMore: false)));
        await Open(picker);
        Assert.Contains("No results", picker.Find("ul[role=listbox]").TextContent, StringComparison.Ordinal);

        var disabled = Render<AdminEntityPicker>(p => p.Add(x => x.Disabled, true).Add(x => x.Search, (_, _) => Task.FromResult(Page("Item", 1))));
        Assert.True(disabled.Find("input").HasAttribute("disabled"));
    }

    [Fact]
    public void A_link_shows_for_an_admin_with_the_read_permission_and_plain_short_text_for_one_without()
    {
        var authorization = new FakeAuthorization();
        Services.AddScoped<IAdminAuthorization>(_ => authorization);
        authorization.Allowed.Add("entities.item.read");

        var allowed = Render<AdminEntityLink>(p => p.Add(x => x.EntityKey, "item").Add(x => x.Id, "1a2b3c4d-1111-2222-3333-444444444444").Add(x => x.Text, "Desk lamp"));
        Assert.Equal("entities/item/details?id=1a2b3c4d-1111-2222-3333-444444444444", allowed.Find("a").GetAttribute("href"));
        Assert.Equal("Desk lamp", allowed.Find("a").TextContent);

        authorization.Allowed.Clear();
        var denied = Render<AdminEntityLink>(p => p.Add(x => x.EntityKey, "item").Add(x => x.Id, "1a2b3c4d-1111-2222-3333-444444444444").Add(x => x.Text, "Desk lamp"));
        Assert.Empty(denied.FindAll("a"));
        Assert.DoesNotContain("Desk lamp", denied.Markup, StringComparison.Ordinal);
        Assert.Equal("1a2b3c4d", denied.Find("code").TextContent);
    }
}
