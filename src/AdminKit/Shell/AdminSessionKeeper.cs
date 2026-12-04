using AdminKit.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;

namespace AdminKit.Shell;

/// <summary>
/// Keeps the admin cookie of an interactive session valid and ends the session in the browser.
/// It loads <c>adminkit-session.js</c>, which reports user input to <see cref="AdminCircuitSession"/>.
/// Every <c>IdleTimeout / 3</c> it sends the keep-alive request, only when there was user input
/// after the last one; the keep-alive renews the cookie within the absolute limit. A 401 from it,
/// or a sign-out of the circuit (<see cref="AdminAuthenticationState.SignedOut"/>), loads the
/// login page. It does nothing in a static render.
/// </summary>
internal sealed class AdminSessionKeeper : ComponentBase, IAsyncDisposable
{
    public const string ModulePath = "./_content/AdminKit/adminkit-session.js";
    public const string KeepAliveUrl = "_session/keepalive";

    private IJSObjectReference? _module;
    private DotNetObjectReference<AdminSessionKeeper>? _reference;
    private ITimer? _timer;
    private int _sending;
    private bool _disposed;

    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private AdminCircuitSession Session { get; set; } = default!;

    [Inject]
    private AdminAuthenticationState Authentication { get; set; } = default!;

    [Inject]
    private IOptions<AdminKitOptions> Options { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    /// <summary>Called by the session script on user input (throttled).</summary>
    [JSInvokable]
    public void OnUserActivity() => Session.RecordActivity(Time.GetUtcNow());

    /// <summary>One keep-alive decision: send when there was user input after the last keep-alive.</summary>
    internal async Task KeepAliveAsync()
    {
        if (_module is null || _disposed || !Session.ShouldSendKeepAlive() || Interlocked.Exchange(ref _sending, 1) == 1)
        {
            return;
        }

        try
        {
            var status = await _module.InvokeAsync<int>("keepAlive", KeepAliveUrl);

            // After the response: the interop answer itself is not user input.
            Session.KeepAliveSent(Time.GetUtcNow());
            if (status == 401)
            {
                Navigation.NavigateTo("login", forceLoad: true);
            }
        }
        catch (JSDisconnectedException)
        {
        }
        finally
        {
            Volatile.Write(ref _sending, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Authentication.SignedOut -= OnSignedOut;
        Interlocked.Exchange(ref _timer, null)?.Dispose();
        if (_module is not null)
        {
            try
            {
                await _module.InvokeVoidAsync("stop");
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }

        _reference?.Dispose();
    }

    /// <inheritdoc />
    protected override void OnInitialized() => Authentication.SignedOut += OnSignedOut;

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // OnAfterRender runs only in an interactive render, never in a static one.
        if (!firstRender || Authentication.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var idle = Options.Value.Session.IdleTimeout;
        _module = await JS.InvokeAsync<IJSObjectReference>("import", ModulePath);
        _reference = DotNetObjectReference.Create(this);
        var throttle = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(1).Ticks, idle.Ticks / 6));
        await _module.InvokeVoidAsync("start", _reference, (long)throttle.TotalMilliseconds);
        if (!_disposed)
        {
            var period = idle / 3;
            _timer = Time.CreateTimer(_ => _ = InvokeAsync(KeepAliveAsync), null, period, period);
        }
    }

    private void OnSignedOut(object? sender, EventArgs e) =>
        _ = InvokeAsync(() => Navigation.NavigateTo("login", forceLoad: true));
}
