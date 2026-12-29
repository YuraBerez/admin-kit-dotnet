using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using AdminKit.Security;
using AdminKit.TestModule;
using AdminKit.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.Tests.Users;

/// <summary>An <see cref="IAdminAuthorization"/> that allows a set of permissions and records the checks.</summary>
internal sealed class FakeAuthorization : IAdminAuthorization
{
    public HashSet<string> Allowed { get; } = new(StringComparer.Ordinal);

    public List<string> Checks { get; } = [];

    /// <summary>The checks made while <see cref="UnitOfWork"/> was active (the database path).</summary>
    public List<string> CheckedInUnit { get; } = [];

    public AdminKit.Tests.Modules.FakeUnitOfWork? UnitOfWork { get; set; }

    public AdminForbiddenReason Denial { get; set; } = AdminForbiddenReason.MissingPermission;

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        Checks.Add(permission);
        return Task.FromResult(Allowed.Contains(permission));
    }

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        Checks.Add(permission);
        if (UnitOfWork is { Active: true })
        {
            CheckedInUnit.Add(permission);
        }

        return Allowed.Contains(permission) ? Task.CompletedTask : throw new AdminForbiddenException(permission, Denial);
    }
}

/// <summary>Keeps every log entry with its event ID.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<(string Category, LogLevel Level, int EventId, string Message, Exception? Exception)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLoggerProvider sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Entries.Enqueue((category, logLevel, eventId.Id, formatter(state, exception), exception));
    }
}

/// <summary>
/// A container with AdminKit and the fake user types: <c>customer</c> and <c>partner</c> are the
/// same <see cref="FakeUserStore"/> class under two keys (type scope), <c>readonly</c> is a
/// <see cref="ReadOnlyUserStore"/>. A "circuit" scope with a signed-in admin, a fake time and a
/// fake authorization.
/// </summary>
internal sealed class UserTestKit : IAsyncDisposable
{
    public static readonly IPAddress Ip = IPAddress.Parse("192.0.2.44");

    private readonly ServiceProvider _provider;

    public UserTestKit(Action<AdminKitBuilder>? configure = null, TimeSpan? timeout = null, DateTimeOffset? now = null)
    {
        Time = new(now ?? new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(Logs).SetMinimumLevel(LogLevel.Trace));
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton(Data);
        var builder = services.AddAdminKit(o =>
        {
            o.UsePostgreSql("Host=localhost");
            o.TotpIssuer = "Example Admin";
        });
        if (configure is not null)
        {
            configure(builder);
        }
        else
        {
            builder
                .AddUserStore<FakeUserStore>("customer", t =>
                {
                    t.DisplayName = "Customers";
                    t.StoreTimeout = timeout ?? TimeSpan.FromSeconds(30);
                    foreach (var field in FakeUserTypes.CustomerFields)
                    {
                        t.Fields.Add(field);
                    }
                })
                .AddUserStore<FakeUserStore>("partner", t => t.DisplayName = "Partners")
                .AddUserStore<ReadOnlyUserStore>("readonly", t => t.DisplayName = "Read only");
        }

        services.AddScoped<IAdminAuthorization>(_ => Authorization);

        // Writes: an in-memory unit of work and audit log (the database versions are in the integration tests).
        Authorization.UnitOfWork = UnitOfWork;
        services.AddSingleton<IAdminUnitOfWork>(UnitOfWork);
        services.AddScoped<IAdminAuditLog>(_ => Audit);
        _provider = services.BuildServiceProvider();
        Circuit = _provider.CreateAsyncScope();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-7"), new Claim(ClaimTypes.Name, "Ada Admin")], AdminKitAuthentication.Scheme)),
            TraceIdentifier = "trace-7",
        };
        http.Connection.RemoteIpAddress = Ip;
        Context = Circuit.ServiceProvider.GetRequiredService<AdminContext>();
        Context.Capture(http);
    }

    public FakeUserData Data { get; } = FakeUserData.Seeded();

    public FakeTimeProvider Time { get; }

    public FakeAuthorization Authorization { get; } = new();

    public CapturingLoggerProvider Logs { get; } = new();

    public AdminKit.Tests.Modules.FakeUnitOfWork UnitOfWork { get; } = new();

    public AdminKit.Tests.Modules.FakeAuditLog Audit { get; } = new();

    public AsyncServiceScope Circuit { get; }

    public AdminContext Context { get; }

    public IServiceProvider Services => _provider;

    public IAdminUserService Users => Circuit.ServiceProvider.GetRequiredService<IAdminUserService>();

    public AdminUserTypeCatalog Catalog => _provider.GetRequiredService<AdminUserTypeCatalog>();

    public AdminUserType Type(string key) => Catalog.Find(key)!;

    /// <summary>Allows <c>users.&lt;key&gt;.read</c>.</summary>
    public UserTestKit AllowRead(string key)
    {
        Authorization.Allowed.Add($"users.{key}.read");
        return this;
    }

    /// <summary>Allows <c>users.&lt;key&gt;.read</c> and <c>users.&lt;key&gt;.&lt;verb&gt;</c>.</summary>
    public UserTestKit Allow(string key, string verb)
    {
        Authorization.Allowed.Add($"users.{key}.read");
        Authorization.Allowed.Add($"users.{key}.{verb}");
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await Circuit.DisposeAsync();
        await _provider.DisposeAsync();
    }
}
