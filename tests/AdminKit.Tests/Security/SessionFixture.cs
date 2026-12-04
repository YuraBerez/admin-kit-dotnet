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

    public AdminSessionValidator Validator => new(Store, MsOptions.Create(Options), Time);

    public ClaimsPrincipal Admin(Guid id, string stamp = "stamp-1", bool mfa = true, DateTimeOffset? authTime = null) =>
        AdminClaims.Create(id, "Ada", "ada@example.com", stamp, authTime ?? Time.GetUtcNow(), mfa);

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
