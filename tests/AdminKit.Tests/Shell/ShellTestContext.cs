using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace AdminKit.Tests.Shell;

/// <summary>A bUnit context with the services that the admin shell needs.</summary>
public abstract class ShellTestContext : BunitContext, IAsyncLifetime
{
    protected ShellTestContext()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(AdminMenu.CreateDefault());
        Services.AddSingleton(AdminState);
    }

    internal AdminAuthenticationState AdminState { get; } = new();

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
