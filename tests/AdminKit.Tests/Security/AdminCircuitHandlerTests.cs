using System.Net;
using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminCircuitHandlerTests
{
    private readonly SessionFixture _fixture = new();
    private readonly Guid _id = Guid.NewGuid();
    private readonly AdminAuthenticationState _state = new();
    private readonly AdminCircuitSession _session = new();
    private int _signedOut;

    public AdminCircuitHandlerTests()
    {
        _fixture.Store.Set(_id);
        _state.SignedOut += (_, _) => _signedOut++;
    }

    [Fact]
    public async Task An_unused_circuit_signs_out_after_the_idle_limit()
    {
        using var handler = await OpenAsync();

        _fixture.Time.Advance(TimeSpan.FromMinutes(30));
        await handler.CheckAsync();
        Assert.Equal(0, _signedOut);

        _fixture.Time.Advance(TimeSpan.FromSeconds(1));
        await handler.CheckAsync();
        Assert.Equal(1, _signedOut);
        Assert.False(_state.User.Identity?.IsAuthenticated);
    }

    [Fact]
    public async Task User_activity_keeps_the_circuit_signed_in()
    {
        using var handler = await OpenAsync();

        for (var i = 0; i < 8; i++)
        {
            _fixture.Time.Advance(TimeSpan.FromMinutes(5));
            _session.RecordActivity(_fixture.Time.GetUtcNow());
            await handler.CheckAsync();
        }

        Assert.Equal(0, _signedOut);
        Assert.True(_state.User.Identity?.IsAuthenticated);
    }

    [Fact]
    public async Task A_changed_stamp_ends_the_circuit_at_the_next_check_after_the_interval()
    {
        using var handler = await OpenAsync();
        _fixture.Store.Set(_id, stamp: "stamp-2");

        _fixture.Time.Advance(TimeSpan.FromSeconds(30));
        _session.RecordActivity(_fixture.Time.GetUtcNow());
        await handler.CheckAsync();
        Assert.Equal(0, _signedOut);

        _fixture.Time.Advance(TimeSpan.FromSeconds(30));
        await handler.CheckAsync();
        Assert.Equal(1, _signedOut);
    }

    [Fact]
    public async Task A_stamp_renewal_ends_every_circuit_of_the_admin()
    {
        using var first = await OpenAsync();
        var secondState = new AdminAuthenticationState();
        var secondSignedOut = 0;
        secondState.SignedOut += (_, _) => secondSignedOut++;
        var request = new DefaultHttpContext { User = _fixture.Admin(_id) };
        AdminKitBranch.MarkAdminRequest(request);
        using var second = _fixture.Handler(request, secondState);
        await second.OnCircuitOpenedAsync(null!, CancellationToken.None);

        // Sign-out in another tab renews the stamp.
        _fixture.Store.Set(_id, stamp: "stamp-after-sign-out");
        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        await first.CheckAsync();
        await second.CheckAsync();

        Assert.Equal(1, _signedOut);
        Assert.Equal(1, secondSignedOut);
    }

    [Fact]
    public async Task The_timer_runs_the_check()
    {
        using var handler = await OpenAsync();
        _fixture.Store.Set(_id, active: false);

        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        await WaitAsync(() => _signedOut == 1);

        Assert.Equal(1, _signedOut);
    }

    [Fact]
    public async Task A_store_failure_keeps_the_circuit_and_the_next_check_runs()
    {
        using var handler = await OpenAsync();
        _fixture.Store.Failure = new InvalidOperationException("database down");

        _fixture.Time.Advance(TimeSpan.FromMinutes(1));
        await handler.CheckAsync();
        Assert.Equal(0, _signedOut);

        _fixture.Store.Failure = null;
        _fixture.Store.Set(_id, active: false);
        await handler.CheckAsync();
        Assert.Equal(1, _signedOut);
    }

    [Fact]
    public async Task The_absolute_limit_ends_an_active_circuit()
    {
        using var handler = await OpenAsync();

        for (var i = 0; i < 17; i++)
        {
            _fixture.Time.Advance(TimeSpan.FromMinutes(29));
            _session.RecordActivity(_fixture.Time.GetUtcNow());
            await handler.CheckAsync();
        }

        Assert.Equal(1, _signedOut);
    }

    [Fact]
    public async Task A_host_circuit_gets_no_timer()
    {
        var request = new DefaultHttpContext { User = _fixture.Admin(_id) };
        using var handler = _fixture.Handler(request, _state, _session);

        await handler.OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.False(_session.IsStarted);
    }

    [Fact]
    public void Keep_alive_only_after_user_activity()
    {
        var session = new AdminCircuitSession();
        var now = _fixture.Time.GetUtcNow();
        session.Start(now);
        Assert.False(session.ShouldSendKeepAlive());

        session.RecordActivity(now.AddMinutes(1));
        Assert.True(session.ShouldSendKeepAlive());

        session.KeepAliveSent(now.AddMinutes(2));
        Assert.False(session.ShouldSendKeepAlive());

        // An older activity report does not move the time back.
        session.RecordActivity(now);
        Assert.False(session.ShouldSendKeepAlive());
        Assert.False(session.IsIdle(now.AddMinutes(31), TimeSpan.FromMinutes(30)));
        Assert.True(session.IsIdle(now.AddMinutes(31).AddSeconds(1), TimeSpan.FromMinutes(30)));
    }

    private async Task<AdminCircuitHandler> OpenAsync()
    {
        var request = new DefaultHttpContext { User = _fixture.Admin(_id) };
        request.Connection.RemoteIpAddress = IPAddress.Loopback;
        AdminKitBranch.MarkAdminRequest(request);
        var handler = _fixture.Handler(request, _state, _session);
        await handler.OnCircuitOpenedAsync(null!, CancellationToken.None);
        return handler;
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }
}
