using AdminKit.Authorization;
using AdminKit.Components;
using AdminKit.Data;
using AdminKit.Modules;
using AdminKit.Roles;
using AdminKit.Security;
using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Data;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;

namespace AdminKit.Tests.Shell;

/// <summary>A bUnit context with the services that the admin shell needs, and the real evaluator on a fake grant store.</summary>
public abstract class ShellTestContext : BunitContext, IAsyncLifetime
{
    protected ShellTestContext()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        var catalog = ModuleKit.Build();
        Services.AddSingleton(catalog);
        Services.AddSingleton(AdminMenu.Create(catalog));
        Services.AddSingleton<AdminModuleStrings>();
        Services.AddSingleton(AdminState);
        Services.AddSingleton(EvaluatorKit.TestRegistry());
        Services.AddSingleton<TimeProvider>(Time);
        Services.AddSingleton<AdminPermissionCache>();
        Services.AddSingleton<IAdminRoleGrantStore>(Grants);
        Services.AddSingleton(new AdminUnitOfWork(new AdminKitDataSource(() => new FakeDataSource()), NullLogger<AdminUnitOfWork>.Instance));
        Services.AddSingleton<IAdminCodeRoleSync>(new FakeCodeRoleSync());
        Services.AddSingleton<AdminPermissionEvaluator>();
        Services.AddSingleton<AdminPermissionsChanged>();
        Services.AddScoped<AdminPageCheck>();
        Services.AddScoped<AdminDashboardTimeZone>();
        Services.AddScoped(sp => new AdminFormat(sp.GetRequiredService<AdminDashboardTimeZone>()));
        Services.AddScoped(sp => new AdminToast(sp.GetRequiredService<MudBlazor.ISnackbar>(), sp.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings>>()));
        Services.AddSingleton(Preferences);
        Services.AddSingleton<IAdminDashboardPreferences>(Preferences);
        Services.AddScoped(sp => new AdminConfirmDialog(sp.GetRequiredService<MudBlazor.IDialogService>(), sp.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings>>()));
        Services.AddScoped<AdminContext>();
        Services.AddScoped<IAdminContext>(sp => sp.GetRequiredService<AdminContext>());
        Services.AddScoped<AdminAuthorization>();
        Services.AddScoped<IAdminAuthorization>(sp => sp.GetRequiredService<AdminAuthorization>());
        Services.AddSingleton(Session);
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions { TotpIssuer = "Example Admin" }));

        // The action bars of the pages: the real runner with the real unit on the fake database and an in-memory audit.
        Services.AddSingleton<IAdminUnitOfWork>(sp => sp.GetRequiredService<AdminUnitOfWork>());
        Services.AddSingleton<IAdminAuditLog>(ActionAudit);
        Services.AddScoped<AdminActionRunner>();
    }

    /// <summary>The dialog provider, after <see cref="RenderDialogs"/>.</summary>
    protected IRenderedComponent<MudBlazor.MudDialogProvider>? Dialogs { get; private set; }

    /// <summary>Renders the dialog and popover providers, so a confirm dialog of a page shows.</summary>
    protected void RenderDialogs()
    {
        Render<MudBlazor.MudPopoverProvider>();
        Dialogs = Render<MudBlazor.MudDialogProvider>();
    }

    /// <summary>The text of the open confirm dialog.</summary>
    protected string DialogText()
    {
        var dialogs = Dialogs!;
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".adminkit-confirm-message")));
        return dialogs.Find(".adminkit-confirm-message").TextContent.Trim();
    }

    /// <summary>Answers the open confirm dialog: the confirm button (primary or danger) or Cancel.</summary>
    protected void Answer(bool confirm)
    {
        var dialogs = Dialogs!;
        dialogs.WaitForAssertion(() => Assert.NotEmpty(dialogs.FindAll(".adminkit-confirm-message")));
        dialogs.Find(confirm ? ".adminkit-button-primary, .adminkit-button-danger" : ".adminkit-button-quiet").Click();
    }

    /// <summary>The audit of the action runner.</summary>
    internal FakeAuditLog ActionAudit { get; } = new();

    internal AdminAuthenticationState AdminState { get; } = new();

    internal FakeGrantStore Grants { get; } = new();

    /// <summary>The own dashboard layout of the admin, in memory.</summary>
    internal FakeDashboardPreferences Preferences { get; } = new();

    internal AdminCircuitSession Session { get; } = new();

    internal Microsoft.Extensions.Time.Testing.FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

    /// <summary>Publishes a committed role change, as the role services do after the commit.</summary>
    internal void PublishRoleChange() =>
        Services.GetRequiredService<AdminPermissionsChanged>().AfterCommit(Services.GetRequiredService<AdminUnitOfWork>(), new AdminRoleChanged(Guid.NewGuid(), "Support", "roles.update"));

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
