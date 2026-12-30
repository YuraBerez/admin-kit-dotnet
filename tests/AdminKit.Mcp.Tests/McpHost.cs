using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;

namespace AdminKit.Mcp.Tests;

/// <summary>
/// An in-process host on a test server with AdminKit on a temporary SQLite file (no Docker), so the SDK
/// legs of CI run these tests. By default the token authenticator of the tests accepts <see cref="Token"/>
/// as the SuperAdmin <see cref="Probe.AdminId"/>; <c>realTokens</c> keeps the token authenticator of the package.
/// </summary>
internal sealed class McpHost : IAsyncDisposable
{
    public const string Endpoint = "/admin/adminkit_mcp";
    public const string Token = "good";

    /// <summary>The test token of a read-only principal (<c>adminkit:ro</c>).</summary>
    public const string ReadOnlyToken = "good-ro";

    /// <summary>The test token of a principal in its MFA window (<c>amr = mfa</c>).</summary>
    public const string MfaToken = "good-mfa";

    private readonly string _folder;

    private McpHost(WebApplication app, string folder, ListLogger logs)
    {
        App = app;
        _folder = folder;
        Logs = logs;
    }

    public WebApplication App { get; }

    public ListLogger Logs { get; }

    public IServiceProvider Services => App.Services;

    public TestServer Server => App.GetTestServer();

    /// <summary>Builds and maps the host. Start failures of <c>MapAdminKit</c> throw from here.</summary>
    public static async Task<McpHost> StartAsync(
        Action<AdminKitBuilder>? admin = null,
        Action<AdminKitBuilder, IConfigurationBuilder>? adminWithConfiguration = null,
        Action<IServiceCollection>? first = null,
        Action<AdminMcpOptions>? mcp = null,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? map = null,
        bool addMcp = true,
        bool realTokens = false,
        LogLevel minimumLevel = LogLevel.Information,
        string? connection = null)
    {
        var folder = Directory.CreateTempSubdirectory("adminkit-mcp-").FullName;
        connection ??= new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "admin.db") }.ToString();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(McpHost).Assembly.GetName().Name });
        builder.WebHost.UseTestServer();
        var logs = new ListLogger();
        builder.Logging.ClearProviders().AddProvider(logs).SetMinimumLevel(minimumLevel);
        first?.Invoke(builder.Services);
        builder.Services.AddDbContext<ShopDb>(o => o.UseSqlite(connection));
        var kit = builder.Services.AddAdminKit(o =>
        {
            o.UseSqlite(connection);
            o.TotpIssuer = "Example Admin";
            o.ApplyMigrationsOnStart = true;
            o.AllowUnpersistedDataProtectionKeys = true;
        });
        admin?.Invoke(kit);
        adminWithConfiguration?.Invoke(kit, builder.Configuration);
        if (addMcp)
        {
            kit.AddMcp(mcp);
            if (!realTokens)
            {
                builder.Services.AddScoped<IAdminMcpTokenAuthenticator, TestAuthenticator>();
            }
        }

        builder.Services.AddSingleton<Probe>();
        services?.Invoke(builder.Services);
        var app = builder.Build();
        try
        {
            app.MapAdminKit();
            map?.Invoke(app);
            await app.StartAsync();
            if (addMcp && !realTokens)
            {
                app.Services.GetRequiredService<Probe>().AdminId = await TokenWorld.SuperAdminAsync(app.Services);
            }
        }
        catch
        {
            await app.DisposeAsync();
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
            throw;
        }

        return new McpHost(app, folder, logs);
    }

    public Probe Probe => Services.GetRequiredService<Probe>();

    public HttpClient Client() => Server.CreateClient();

    /// <summary>A real SDK client over Streamable HTTP on the test server.</summary>
    public async Task<McpClient> McpClientAsync(string path, string? token = Token)
    {
        var http = Server.CreateClient();
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, path) }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }
}

/// <summary>Counters and captures of one host.</summary>
internal sealed class Probe
{
    public int HostDelegate;
    public int HostTool;
    public int HostPrompt;
    public int HostResource;
    public int HostRequestFilter;
    public int HostMessageFilter;
    public int AdminTool;
    public Endpoint? AuthenticatedEndpoint;

    /// <summary>The SuperAdmin that <see cref="TestAuthenticator"/> signs in.</summary>
    public Guid AdminId;

    /// <summary>The token ID (<c>adminkit:tid</c>) of the principal of <see cref="TestAuthenticator"/>.</summary>
    public Guid TokenId = Guid.NewGuid();
}

/// <summary>Accepts the bearer token <see cref="McpHost.Token"/> as an admin principal; records the endpoint.</summary>
internal sealed class TestAuthenticator(Probe probe) : IAdminMcpTokenAuthenticator
{
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        probe.AuthenticatedEndpoint = context.GetEndpoint();
        var header = context.Request.Headers.Authorization.ToString();
        if (header.Length == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var readOnly = header == "Bearer " + McpHost.ReadOnlyToken;
        var mfa = header == "Bearer " + McpHost.MfaToken;
        if (header != "Bearer " + McpHost.Token && !readOnly && !mfa)
        {
            return Task.FromResult(AuthenticateResult.Fail("Unknown token."));
        }

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, probe.AdminId.ToString()),
            new(ClaimTypes.Name, "Token admin"),
            new("adminkit:tid", probe.TokenId.ToString()),
            new("adminkit:via", "mcp"),
        ];
        if (readOnly)
        {
            claims.Add(new Claim(Tokens.AdminMcpClaims.ReadOnly, "true"));
        }

        if (mfa)
        {
            claims.Add(new Claim("amr", "mfa"));
        }

        var identity = new ClaimsIdentity(claims, "AdminKit");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AdminMcpAuthentication.Scheme)));
    }
}

/// <summary>Keeps every log entry of a host.</summary>
internal sealed class ListLogger : ILoggerProvider
{
    public ConcurrentQueue<(LogLevel Level, string Category, string Message)> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Category(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Category(ListLogger owner, string name) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Entries.Enqueue((logLevel, name, formatter(state, exception)));
    }
}
