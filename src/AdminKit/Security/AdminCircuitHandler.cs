using AdminKit.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>
/// Fills the circuit's <see cref="AdminContext"/> from the hub request when an admin circuit opens,
/// and then checks the session of the circuit on a timer: the idle limit from the last user
/// activity, and the rules of <see cref="AdminSessionValidator"/> (absolute limit, MFA policy,
/// security stamp at most once per interval). A failed check signs the circuit out. Host circuits
/// are not changed.
/// </summary>
internal sealed partial class AdminCircuitHandler(
    IHttpContextAccessor accessor,
    AdminContext context,
    AdminAuthenticationState authentication,
    AdminCircuitSession session,
    AdminSessionValidator validator,
    IOptions<AdminKitOptions> options,
    TimeProvider time,
    ILogger<AdminCircuitHandler> logger) : CircuitHandler, IDisposable
{
    /// <summary>How often a circuit checks its session.</summary>
    public static readonly TimeSpan CheckPeriod = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _closed = new();
    private ITimer? _timer;
    private DateTimeOffset? _lastCheck;
    private int _checking;

    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } http && AdminKitBranch.IsAdminRequest(http))
        {
            context.Capture(http);
            if (authentication.User.Identity?.IsAuthenticated == true)
            {
                Start(AdminClaims.GetChecked(http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Properties));
            }
        }

        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Starts the checks; <paramref name="lastCheck"/> is the stamp check time of the hub request's cookie.</summary>
    internal void Start(DateTimeOffset? lastCheck)
    {
        _lastCheck = lastCheck ?? time.GetUtcNow();
        session.Start(time.GetUtcNow());
        _timer = time.CreateTimer(_ => _ = CheckAsync(), null, CheckPeriod, CheckPeriod);
    }

    /// <summary>One check of the circuit session. Runs on the timer; tests call it directly.</summary>
    internal async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        try
        {
            var user = authentication.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                StopTimer();
                return;
            }

            if (session.IsIdle(time.GetUtcNow(), options.Value.Session.IdleTimeout))
            {
                SignOut();
                return;
            }

            var check = await validator.ValidateAsync(user, _lastCheck, _closed.Token).ConfigureAwait(false);
            if (!check.IsValid)
            {
                SignOut();
            }
            else if (check.CheckedAt is { } checkedAt)
            {
                _lastCheck = checkedAt;
            }
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // For example the database is down: the next tick tries again; every request still checks.
            LogCheckFailed(logger, exception);
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    public void Dispose()
    {
        StopTimer();
        if (!_closed.IsCancellationRequested)
        {
            _closed.Cancel();
        }

        _closed.Dispose();
    }

    private void SignOut()
    {
        StopTimer();
        authentication.SignOut();
    }

    private void StopTimer() => Interlocked.Exchange(ref _timer, null)?.Dispose();

    [LoggerMessage(EventId = 110, Level = LogLevel.Warning, Message = "The session check of an admin circuit failed. It runs again at the next tick.")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
