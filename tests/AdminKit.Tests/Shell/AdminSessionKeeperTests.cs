using AdminKit.Security;
using AdminKit.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminSessionKeeperTests : ShellTestContext
{
    private readonly BunitJSModuleInterop _module;

    public AdminSessionKeeperTests()
    {
        JSInterop.Mode = JSRuntimeMode.Strict;
        _module = JSInterop.SetupModule(AdminSessionKeeper.ModulePath);
        _module.SetupVoid("start", _ => true).SetVoidResult();
        _module.SetupVoid("stop").SetVoidResult();
        AdminState.Set(new Security.SessionFixture().Admin(Guid.NewGuid()));
        Session.Start(Time.GetUtcNow());
    }

    [Fact]
    public async Task The_keep_alive_is_sent_only_after_user_activity()
    {
        var keepAlive = _module.Setup<int>("keepAlive", AdminSessionKeeper.KeepAliveUrl);
        keepAlive.SetResult(204);
        var cut = Render<AdminSessionKeeper>();

        Time.Advance(TimeSpan.FromMinutes(10));
        await cut.InvokeAsync(cut.Instance.KeepAliveAsync);
        Assert.Empty(keepAlive.Invocations);

        cut.Instance.OnUserActivity();
        Time.Advance(TimeSpan.FromMinutes(1));
        await cut.InvokeAsync(cut.Instance.KeepAliveAsync);
        Assert.Single(keepAlive.Invocations);

        // The keep-alive is not activity: no second request without new input.
        await cut.InvokeAsync(cut.Instance.KeepAliveAsync);
        Assert.Single(keepAlive.Invocations);
    }

    [Fact]
    public async Task The_timer_sends_the_keep_alive_every_third_of_the_idle_limit()
    {
        var keepAlive = _module.Setup<int>("keepAlive", AdminSessionKeeper.KeepAliveUrl);
        keepAlive.SetResult(204);
        var cut = Render<AdminSessionKeeper>();
        Time.Advance(TimeSpan.FromSeconds(1));
        cut.Instance.OnUserActivity();

        Time.Advance(TimeSpan.FromMinutes(10));
        cut.WaitForAssertion(() => Assert.Single(keepAlive.Invocations));
    }

    [Fact]
    public async Task A_401_from_the_keep_alive_loads_the_login_page()
    {
        _module.Setup<int>("keepAlive", AdminSessionKeeper.KeepAliveUrl).SetResult(401);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var cut = Render<AdminSessionKeeper>();
        Time.Advance(TimeSpan.FromSeconds(1));
        cut.Instance.OnUserActivity();

        await cut.InvokeAsync(cut.Instance.KeepAliveAsync);

        Assert.EndsWith("/login", navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sign_out_of_the_circuit_loads_the_login_page()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        Render<AdminSessionKeeper>();

        AdminState.SignOut();

        Assert.EndsWith("/login", navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void An_anonymous_user_loads_no_module()
    {
        AdminState.Set(new System.Security.Claims.ClaimsPrincipal());
        Render<AdminSessionKeeper>();

        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "import");
    }
}
