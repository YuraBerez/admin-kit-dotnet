using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using MudBlazor;

namespace AdminKit.Tests.Components;

public sealed class AdminConfirmDialogTests : ShellTestContext
{
    private AdminConfirmDialog Service => new(Services.GetRequiredService<IDialogService>(), Services.GetRequiredService<IStringLocalizer<AdminKitStrings>>());

    private IRenderedComponent<MudDialogProvider> Provider() => Render<MudDialogProvider>();

    [Fact]
    public async Task Confirm_returns_true()
    {
        var provider = Provider();

        var answer = Service.ConfirmAsync("Remove", "Remove the item?", "Remove");
        provider.WaitForAssertion(() => provider.Find(".adminkit-button-primary").Click());

        Assert.True(await answer);
    }

    [Fact]
    public async Task The_dialog_has_the_kit_class_for_the_token_styles()
    {
        var provider = Provider();

        var answer = Service.ConfirmAsync("Remove", "Remove the item?", "Remove");
        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll(".mud-dialog.adminkit-confirm")));
        provider.Find(".adminkit-button-primary").Click();

        Assert.True(await answer);
    }

    [Fact]
    public async Task Cancel_returns_false_and_has_the_default_text()
    {
        var provider = Provider();

        var answer = Service.ConfirmAsync("Remove", "Remove the item?", "Remove");
        provider.WaitForAssertion(() => Assert.Equal("Cancel", provider.Find(".adminkit-button-quiet").TextContent.Trim()));
        provider.Find(".adminkit-button-quiet").Click();

        Assert.False(await answer);
    }

    [Fact]
    public async Task The_title_message_and_texts_show_and_a_cancelled_token_closes_the_dialog()
    {
        var provider = Provider();
        using var cts = new CancellationTokenSource();

        var answer = Service.ConfirmAsync("Remove item", "Remove the item?", "Yes, remove", cancelText: "Keep", ct: cts.Token);
        provider.WaitForAssertion(() => Assert.Contains("Remove item", provider.Markup, StringComparison.Ordinal));
        Assert.Contains("Remove the item?", provider.Find(".adminkit-confirm-message").TextContent, StringComparison.Ordinal);
        Assert.Equal("Yes, remove", provider.Find(".adminkit-button-primary").TextContent.Trim());
        Assert.Equal("Keep", provider.Find(".adminkit-button-quiet").TextContent.Trim());

        await provider.InvokeAsync(() => cts.Cancel());

        await Assert.ThrowsAsync<OperationCanceledException>(() => answer);
    }

    [Fact]
    public async Task A_destructive_confirm_has_the_danger_look()
    {
        var provider = Provider();

        var answer = Service.ConfirmAsync("Delete", "Delete it?", "Delete", destructive: true);
        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll(".adminkit-button-danger")));
        Assert.Empty(provider.FindAll(".adminkit-button-primary"));
        provider.Find(".adminkit-button-danger").Click();

        Assert.True(await answer);
    }
}
