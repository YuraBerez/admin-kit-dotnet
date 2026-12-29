using AdminKit.Challenges.Pages;
using AdminKit.Components;
using AdminKit.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;

namespace AdminKit.Challenges.Tests;

/// <summary>The services of a challenge page over the in-memory store, with the dialog and popover providers rendered.</summary>
public abstract class ChallengePageContext : BunitContext, IAsyncLifetime
{
    protected ChallengePageContext(params string[] permissions)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddOptions<AdminKitOptions>();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton(Store);
        Services.AddSingleton<IChallengeStore>(Store);
        Services.AddSingleton(Store.Options);
        Services.AddSingleton<IAdminAuthorization>(Access = new FakeAuthorization(permissions));
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddSingleton<IAdminAuditLog>(Audit);
        Services.AddScoped<ChallengeService>();
        Services.AddSingleton<TimeProvider>(TimeProvider.System);
        Services.AddScoped(sp => new AdminFormat(new AdminDashboardTimeZone(sp.GetRequiredService<IOptions<AdminKitOptions>>(), sp.GetRequiredService<TimeProvider>())));
        Services.AddScoped(sp => new AdminToast(sp.GetRequiredService<ISnackbar>(), sp.GetRequiredService<IStringLocalizer<AdminKitStrings>>()));
        Services.AddScoped(sp => new AdminConfirmDialog(sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IStringLocalizer<AdminKitStrings>>()));
    }

    private protected MemoryChallengeStore Store { get; } = new();

    private protected FakeAuthorization Access { get; }

    private protected FakeAuditLog Audit { get; } = new();

    protected IRenderedComponent<MudDialogProvider>? Dialogs { get; private set; }

    public Task InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are async-disposable; the synchronous dispose of the container refuses them.
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    protected IRenderedComponent<TPage> RenderPage<TPage>(Action<ComponentParameterCollectionBuilder<TPage>>? parameters = null)
        where TPage : Microsoft.AspNetCore.Components.IComponent
    {
        Render<MudPopoverProvider>();
        Dialogs = Render<MudDialogProvider>();
        return parameters is null ? Render<TPage>() : Render(parameters);
    }

    /// <summary>Answers the open confirm dialog: the confirm button (primary or danger) or Cancel.</summary>
    protected void Answer(bool confirm)
    {
        var dialogs = Dialogs!;
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".adminkit-confirm-message")));
        dialogs.Find(confirm ? ".adminkit-button-primary, .adminkit-button-danger" : ".adminkit-button-quiet").Click();
    }

    protected string DialogText()
    {
        var dialogs = Dialogs!;
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".adminkit-confirm-message")));
        return dialogs.Markup;
    }
}
