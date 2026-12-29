using System.Security.Claims;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace AdminKit.Tests.Security;

/// <summary>A fake clock, options and stored admin state for the session rules.</summary>
internal sealed class SessionFixture
{
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

    public AdminKitOptions Options { get; } = new() { TotpIssuer = "Example Admin" };

    public FakeSessionStore Store { get; } = new();

    public FakeSessionRegistry Sessions { get; } = new();

    public AdminSessionValidator Validator => new(Store, Sessions, MsOptions.Create(Options), Time);

    public ClaimsPrincipal Admin(Guid id, string stamp = "stamp-1", bool mfa = true, DateTimeOffset? authTime = null, Guid? sessionId = null) =>
        AdminClaims.Create(id, "Ada", "ada@example.com", stamp, authTime ?? Time.GetUtcNow(), mfa, sessionId ?? Sessions.Default);

    public AdminCircuitHandler Handler(HttpContext? request, AdminAuthenticationState state, AdminCircuitSession? session = null, AdminContext? context = null) =>
        new(
            new HttpContextAccessor { HttpContext = request },
            context ?? new AdminContext(state),
            state,
            session ?? new AdminCircuitSession(),
            Validator,
            MsOptions.Create(Options),
            Time,
            NullLogger<AdminCircuitHandler>.Instance);
}

internal sealed class FakeSessionStore : IAdminSessionStore
{
    private readonly Dictionary<Guid, AdminSessionState> _admins = [];

    public int Reads { get; private set; }

    public Exception? Failure { get; set; }

    public void Set(Guid id, string stamp = "stamp-1", bool active = true) => _admins[id] = new AdminSessionState(stamp, active);

    public void Remove(Guid id) => _admins.Remove(id);

    public Task<AdminSessionState?> FindAsync(Guid adminId, CancellationToken cancellationToken)
    {
        Reads++;
        if (Failure is not null)
        {
            throw Failure;
        }

        return Task.FromResult(_admins.GetValueOrDefault(adminId));
    }
}

/// <summary>A session registry in memory: every session is active unless it is ended.</summary>
internal sealed class FakeSessionRegistry : IAdminSessionRegistry
{
    private readonly HashSet<Guid> _ended = [];

    /// <summary>The session ID of the principals that the fixture makes.</summary>
    public Guid Default { get; } = Guid.NewGuid();

    private readonly Dictionary<Guid, Guid> _owners = [];

    public int Reads { get; private set; }

    /// <summary>Gives a session to one admin; another admin's ID with this session ID is then not active.</summary>
    public void Bind(Guid sessionId, Guid adminId) => _owners[sessionId] = adminId;

    public void End(Guid? sessionId = null) => _ended.Add(sessionId ?? Default);

    public Task<bool> IsActiveAsync(Guid sessionId, Guid adminId, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(!_ended.Contains(sessionId) && (!_owners.TryGetValue(sessionId, out var owner) || owner == adminId));
    }

    public Task StartAsync(AdminSessionStart start, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<bool> ContinueAsync(Guid sessionId, string stamp, CancellationToken cancellationToken) => Task.FromResult(!_ended.Contains(sessionId));
}
