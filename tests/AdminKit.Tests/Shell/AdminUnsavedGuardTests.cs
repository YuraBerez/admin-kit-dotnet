using AdminKit.Entities;
using AdminKit.Shell;
using AdminKit.Tests.Entities;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Tests.Shell;

public sealed class AdminUnsavedGuardTests : ShellTestContext
{
    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<AdminUnsavedGuard> Guard(bool dirty) => Render<AdminUnsavedGuard>(p => p.Add(g => g.Dirty, dirty));

    [Fact]
    public async Task A_dirty_guard_prevents_the_navigation_and_asks_and_Stay_keeps_the_page()
    {
        var provider = Render<MudDialogProvider>();
        Guard(dirty: true);
        var start = Navigation.Uri;

        Navigation.NavigateTo("entities/other");

        provider.WaitForAssertion(() => Assert.Contains("Leave without saving?", provider.Markup, StringComparison.Ordinal));
        Assert.Equal("Stay", provider.Find(".adminkit-button-quiet").TextContent.Trim());
        provider.Find(".adminkit-button-quiet").Click();
        await Task.Yield();

        Assert.Equal(start, Navigation.Uri);
    }

    [Fact]
    public async Task Leave_navigates_to_the_target_once_without_a_second_question()
    {
        var provider = Render<MudDialogProvider>();
        Guard(dirty: true);

        Navigation.NavigateTo("entities/other");
        provider.WaitForAssertion(() => Assert.Contains("Leave without saving?", provider.Markup, StringComparison.Ordinal));
        Assert.Equal("Leave", provider.Find(".adminkit-button-danger").TextContent.Trim());
        provider.Find(".adminkit-button-danger").Click();
        await Task.Yield();

        provider.WaitForAssertion(() => Assert.EndsWith("entities/other", Navigation.Uri, StringComparison.Ordinal));
        Assert.DoesNotContain("Leave without saving?", provider.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clean_guard_lets_the_navigation_pass_and_a_fresh_guard_after_a_reconnect_has_nothing_to_ask()
    {
        var provider = Render<MudDialogProvider>();
        Guard(dirty: false);

        Navigation.NavigateTo("entities/other");

        Assert.EndsWith("entities/other", Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("Leave without saving?", provider.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Release_turns_the_guard_off_on_the_component_even_when_the_Dirty_parameter_is_still_true()
    {
        var provider = Render<MudDialogProvider>();
        var guard = Guard(dirty: true);
        Assert.True(guard.Instance.Active);

        // No parent render: the parameter is still true.
        await guard.InvokeAsync(guard.Instance.Release);
        Navigation.NavigateTo("entities/other");

        Assert.True(guard.Instance.Dirty);
        Assert.False(guard.Instance.Active);
        Assert.EndsWith("entities/other", Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("Leave without saving?", provider.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_form_that_is_clean_again_is_guarded_at_its_next_change()
    {
        var guard = Guard(dirty: true);
        await guard.InvokeAsync(guard.Instance.Release);

        guard.Render(p => p.Add(g => g.Dirty, false));
        guard.Render(p => p.Add(g => g.Dirty, true));

        Assert.True(guard.Instance.Active);
    }
}

public sealed class EntityFormGuardTests : ShellTestContext
{
    public EntityFormGuardTests()
    {
        var options = new AdminEntityOptions<ShopTag> { DisplayName = "Tags" };
        options.Operations = AdminEntityOperations.Read | AdminEntityOperations.Create | AdminEntityOperations.Update;
        options.Title(t => t.Text);
        options.Column(t => t.Text);
        options.Field(t => t.Text);
        Catalog = AdminEntityCatalog.Build([new AdminEntity<ShopDbContext, ShopTag>("tag", options)], []);
        Services.AddSingleton(Catalog);
        Services.AddSingleton<IAdminEntityService>(Service);
        Services.AddSingleton<AdminEntityValues>();
    }

    internal AdminEntityCatalog Catalog { get; }

    internal FakeEntityService Service { get; } = new();

    private NavigationManager Navigation => Services.GetRequiredService<NavigationManager>();

    [Fact]
    public async Task A_changed_form_asks_before_it_leaves_and_Save_navigates_without_a_question()
    {
        Service.Record = _ => new AdminEntityRecord("3", "red", ["red"], [], null);
        var provider = Render<MudDialogProvider>();
        Navigation.NavigateTo("entities/tag/edit?id=3");
        var page = Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));

        // Nothing changed: leaving is free.
        await page.Find(".adminkit-entity-input-text input").InputAsync(new() { Value = "blue" });
        var edit = Navigation.Uri;
        Navigation.NavigateTo("entities/other");
        provider.WaitForAssertion(() => Assert.Contains("Leave without saving?", provider.Markup, StringComparison.Ordinal));
        Assert.Equal(edit, Navigation.Uri);
        provider.Find(".adminkit-button-quiet").Click();
        await Task.Yield();

        // Save clears the guard on the component, so the navigation after the save is not asked.
        await page.Find(".adminkit-form-actions .adminkit-button-primary").ClickAsync(new());

        Assert.EndsWith("entities/tag/details?id=7", Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("Leave without saving?", provider.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_form_after_a_reconnect_is_clean_and_does_not_ask()
    {
        Service.Record = _ => new AdminEntityRecord("3", "red", ["red"], [], null);
        var provider = Render<MudDialogProvider>();
        Navigation.NavigateTo("entities/tag/edit?id=3");
        Render<EntityEdit>(p => p.Add(c => c.Entity, "tag"));

        Navigation.NavigateTo("entities/other");

        Assert.EndsWith("entities/other", Navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain("Leave without saving?", provider.Markup, StringComparison.Ordinal);
    }
}
