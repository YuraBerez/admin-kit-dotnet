namespace AdminKit.Security;

/// <summary>
/// The activity state of one admin circuit (scoped to the circuit). Activity is user input that
/// the session script reports (pointer, key, wheel, touch). It is not the circuit's inbound
/// activity: in .NET 10 a render acknowledgement from the browser is inbound activity too, so a
/// server push would keep an unused tab signed in.
/// </summary>
internal sealed class AdminCircuitSession
{
    private readonly Lock _lock = new();
    private DateTimeOffset _lastActivity;
    private DateTimeOffset _lastKeepAlive;

    public bool IsStarted { get; private set; }

    /// <summary>Starts at circuit open: the page load that opened it is the last activity and renewed the cookie.</summary>
    public void Start(DateTimeOffset now)
    {
        lock (_lock)
        {
            _lastActivity = now;
            _lastKeepAlive = now;
            IsStarted = true;
        }
    }

    public void RecordActivity(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (now > _lastActivity)
            {
                _lastActivity = now;
            }
        }
    }

    /// <summary>True when the last activity is older than <paramref name="idleTimeout"/>.</summary>
    public bool IsIdle(DateTimeOffset now, TimeSpan idleTimeout)
    {
        lock (_lock)
        {
            return IsStarted && now - _lastActivity > idleTimeout;
        }
    }

    /// <summary>True when there was activity after the last keep-alive. The keep-alive is not activity itself.</summary>
    public bool ShouldSendKeepAlive()
    {
        lock (_lock)
        {
            return IsStarted && _lastActivity > _lastKeepAlive;
        }
    }

    public void KeepAliveSent(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (now > _lastKeepAlive)
            {
                _lastKeepAlive = now;
            }
        }
    }
}
