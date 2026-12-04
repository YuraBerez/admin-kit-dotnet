using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.Tests.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Tests.Authorization;

/// <summary>A clock that moves only when a test moves it.</summary>
internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Role grants in memory, with a count of reads and a hook inside a read.</summary>
internal sealed class FakeGrantStore : IAdminRoleGrantStore
{
    private readonly Dictionary<Guid, List<AdminRoleGrant>> _grants = [];

    public int Reads { get; private set; }

    /// <summary>Runs inside a read, after the query and before the result returns.</summary>
    public Action? DuringRead { get; set; }

    /// <summary>When set, a read waits for this task before it returns (a slow database).</summary>
    public Task? Gate { get; set; }

    public FakeGrantStore Grant(Guid adminId, Guid roleId, string kind, params string[] permissions)
    {
        if (!_grants.TryGetValue(adminId, out var list))
        {
            list = [];
            _grants[adminId] = list;
        }

        list.Add(new AdminRoleGrant(roleId, kind, permissions));
        return this;
    }

    public FakeGrantStore Custom(Guid adminId, params string[] permissions) => Grant(adminId, Guid.NewGuid(), AdminRoleKinds.Custom, permissions);

    public FakeGrantStore BuiltIn(Guid adminId, Guid roleId) => Grant(adminId, roleId, AdminRoleKinds.BuiltIn);

    public void Clear(Guid adminId) => _grants.Remove(adminId);

    public async Task<IReadOnlyList<AdminRoleGrant>> GetGrantsAsync(Guid adminId, CancellationToken cancellationToken)
    {
        Reads++;
        IReadOnlyList<AdminRoleGrant> result = _grants.TryGetValue(adminId, out var list) ? [.. list] : [];
        DuringRead?.Invoke();
        if (Gate is { } gate)
        {
            await gate;
        }

        return result;
    }
}

/// <summary>A code role sync that is ready or not, with a count of calls.</summary>
internal sealed class FakeCodeRoleSync : IAdminCodeRoleSync
{
    public bool Ready { get; set; } = true;

    public int Calls { get; private set; }

    public Task<bool> EnsureSyncedAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(Ready);
    }
}

/// <summary>The evaluator with a fake store, a manual clock and a unit of work on a fake database.</summary>
internal sealed class EvaluatorKit
{
    public const string Read = "test.read";
    public const string Write = "test.write";
    public const string Secret = "test.secret";
    public const string ManagerRead = "test.manager_read";

    public EvaluatorKit(AdminPermissionRegistry? registry = null)
    {
        Registry = registry ?? TestRegistry();
        Cache = new AdminPermissionCache(Time);
        UnitOfWork = new AdminUnitOfWork(new AdminKitDataSource(() => DataSource), NullLogger<AdminUnitOfWork>.Instance);
        Evaluator = new AdminPermissionEvaluator(Registry, Store, Cache, UnitOfWork, CodeRoles, NullLogger<AdminPermissionEvaluator>.Instance);
    }

    public ManualTime Time { get; } = new();

    public FakeGrantStore Store { get; } = new();

    public FakeCodeRoleSync CodeRoles { get; } = new();

    public FakeDataSource DataSource { get; } = new();

    public AdminPermissionRegistry Registry { get; }

    public AdminPermissionCache Cache { get; }

    public AdminUnitOfWork UnitOfWork { get; }

    public AdminPermissionEvaluator Evaluator { get; }

    public static IReadOnlyList<AdminPermissionDefinition> TestPermissions { get; } =
    [
        new(Read, "test", "Read test data", AdminBuiltInRoles.Admin),
        new(Write, "test", "Write test data"),
        new(Secret, "test", "Secret test data", Sensitive: true),
        new(ManagerRead, "test", "Manager data", AdminBuiltInRoles.Manager | AdminBuiltInRoles.Admin),
    ];

    public static AdminPermissionRegistry TestRegistry() => AdminPermissionRegistry.Build([.. AdminBuiltInModules.Permissions, .. TestPermissions], []);

    public Task<AdminForbiddenReason?> CheckAsync(ClaimsPrincipal user, string permission, bool mfa = false) =>
        Evaluator.CheckAsync(user, mfa, permission, CancellationToken.None);
}

internal static class Principals
{
    public static ClaimsPrincipal Admin(Guid id, bool mfa = false) => Admin(id.ToString(), mfa);

    public static ClaimsPrincipal Admin(string id, bool mfa = false)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, "Test Admin"), new(AdminSessionClaims.AuthenticationMethod, "pwd") };
        if (mfa)
        {
            claims.Add(new Claim(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme));
    }

    /// <summary>A host principal (for example a JWT user) with the same ID claim.</summary>
    public static ClaimsPrincipal Host(Guid id) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id.ToString())], "Bearer"));

    public static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());
}

/// <summary>Keeps the level and message of every log entry.</summary>
internal sealed class ListLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
{
    public List<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception), exception));
}
