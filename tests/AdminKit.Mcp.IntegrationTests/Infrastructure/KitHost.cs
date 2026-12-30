using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AdminKit.Mcp.IntegrationTests.Infrastructure;

/// <summary>A clock that moves only when a test moves it. Timers keep the real time.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>
/// A host on Kestrel (a real TCP port on the loopback address) with AdminKit, the MCP module with its real token
/// authenticator, the feature flags module and the shop entities, on a real database. Two hosts on one connection
/// string are two instances of one deployment.
/// </summary>
internal sealed class KitHost : IAsyncDisposable
{
    public const string Endpoint = "/admin/adminkit_mcp";
    public const string Password = "correct horse battery staple";
    public const string FlagKey = "Checkout:NewFlow";

    private KitHost(WebApplication app, Uri address)
    {
        App = app;
        Address = address;
    }

    public WebApplication App { get; }

    public Uri Address { get; }

    public IServiceProvider Services => App.Services;

    public static async Task<KitHost> StartAsync(
        Provider provider,
        string connection,
        ManualTime time,
        Action<AdminMcpOptions>? mcp = null,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(KitHost).Assembly.GetName().Name });
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddDbContext<ShopDb>(o =>
        {
            if (provider == Provider.PostgreSql)
            {
                o.UseNpgsql(connection);
            }
            else
            {
                o.UseSqlServer(connection);
            }
        });
        var kit = builder.Services.AddAdminKit(o =>
        {
            if (provider == Provider.PostgreSql)
            {
                o.UsePostgreSql(connection);
            }
            else
            {
                o.UseSqlServer(connection);
            }

            o.TotpIssuer = "Example Admin";
            o.Mfa = AdminMfaPolicy.SensitivePermissionsOnly;
            o.ApplyMigrationsOnStart = true;
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop();
        kit.AddFeatureFlags(builder.Configuration, f => f.AddFlag(FlagKey));
        kit.AddMcp(m =>
        {
            Shop.Options(m);
            m.FeatureFlags.AllowWrites = true;
            mcp?.Invoke(m);
        });
        services?.Invoke(builder.Services);
        var app = builder.Build();
        try
        {
            app.MapAdminKit();
            map?.Invoke(app);
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new KitHost(app, new Uri(address));
    }

    /// <summary>Creates the shop tables and adds the rows: customer 1, orders 1 to <paramref name="orders"/>, product 1.</summary>
    public async Task SeedAsync(int orders = 3)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        db.Customers.Add(new Customer { Id = 1, Name = "Ada", CardNumber = Shop.CardMarker, Version = 5 });
        db.Orders.AddRange(Enumerable.Range(1, orders).Select(i => new Order { Id = i, Number = $"A-{i:000}", Secret = Shop.SecretMarker + i, Version = 5 }));
        db.Products.Add(new Product { Id = 1, Name = "Lamp" });
        await db.SaveChangesAsync();
    }

    /// <summary>An HTTP client of the host that keeps no cookies and follows no redirects.</summary>
    public HttpClient Client() =>
        new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = Address };

    /// <summary>A real SDK client over Streamable HTTP with the bearer token.</summary>
    public async Task<McpClient> McpAsync(string token, string path = Endpoint)
    {
        var http = Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(Address, path) }, http, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    /// <summary>A real SDK client with no credentials (a host MCP endpoint).</summary>
    public async Task<McpClient> AnonymousMcpAsync(string path)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(Address, path) }, Client(), ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }

    /// <summary>A raw <c>tools/list</c> POST to the MCP endpoint with these headers.</summary>
    public async Task<HttpResponseMessage> PostAsync(string? authorization, string? cookie = null, string? origin = null, string path = Endpoint)
    {
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    /// <summary>A GET of an admin page with a cookie.</summary>
    public async Task<HttpResponseMessage> GetPageAsync(string path, string cookie)
    {
        using var client = Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    // ---- Admins, sessions and tokens -------------------------------------------------------------------------

    /// <summary>An active admin with <see cref="Password"/> and a custom role with <paramref name="permissions"/>.</summary>
    public async Task<Guid> AdminAsync(params string[] permissions)
    {
        var id = Guid.CreateVersion7();
        var email = $"admin-{id:N}@example.com";
        var now = Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var hash = Services.GetRequiredService<IAdminPasswordHasher>().Hash(Password);
        await InUnitAsync(async (db, ct) =>
        {
            db.Admins.Add(new AdminAccount
            {
                Id = id,
                Email = email,
                NormalizedEmail = email.ToUpperInvariant(),
                DisplayName = "Ada " + id.ToString("N")[..6],
                PasswordHash = hash,
                PasswordChangedAt = now,
                SecurityStamp = AdminSecrets.CreateSecurityStamp(),
                TokenStamp = AdminSecrets.CreateSecurityStamp(),
                IsActive = true,
                CreatedAt = now,
                CreatedBy = "system:test",
                Version = 1,
            });
            var role = new AdminRole
            {
                Id = Guid.CreateVersion7(),
                Name = "role-" + id.ToString("N")[..12],
                NormalizedName = "ROLE-" + id.ToString("N")[..12].ToUpperInvariant(),
                Kind = AdminRoleKinds.Custom,
                CreatedAt = now,
                UpdatedAt = now,
                UpdatedBy = "system:test",
                Version = 1,
            };
            role.Permissions.AddRange(permissions.Distinct(StringComparer.Ordinal).Select(p => new AdminRolePermission { RoleId = role.Id, Permission = p }));
            db.Roles.Add(role);
            await db.SaveChangesAsync(ct);
            db.RoleAssignments.Add(new AdminRoleAssignment { AdminId = id, RoleId = role.Id, AssignedAt = now, AssignedBy = "system:test" });
            await db.SaveChangesAsync(ct);
            return true;
        });
        Services.GetRequiredService<AdminPermissionCache>().Invalidate();
        return id;
    }

    /// <summary>A cookie principal of the admin with the current security stamp and a stored session row.</summary>
    public async Task<ClaimsPrincipal> SessionAsync(Guid adminId, bool mfa = true)
    {
        var row = await RowAsync(adminId);
        var now = Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var sessionId = Guid.NewGuid();
        await Services.GetRequiredService<IAdminSessionRegistry>().StartAsync(
            new AdminSessionStart(sessionId, adminId, row.SecurityStamp, "Test browser", null, now, now + TimeSpan.FromHours(8)), CancellationToken.None);
        return AdminClaims.Create(adminId, row.DisplayName, row.Email, row.SecurityStamp, now, mfa, sessionId);
    }

    /// <summary>The admin cookie of a principal, protected with the cookie options of the host (as a sign-in writes it).</summary>
    public string Cookie(ClaimsPrincipal principal)
    {
        var options = Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AdminKitAuthentication.Scheme);
        var now = Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now + options.ExpireTimeSpan };
        AdminClaims.SetChecked(properties, now);
        var ticket = new AuthenticationTicket(principal, properties, AdminKitAuthentication.Scheme);
        return $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
    }

    /// <summary>A scope whose admin is <paramref name="user"/> (the cookie session of the token UI).</summary>
    public AsyncServiceScope Scope(ClaimsPrincipal user)
    {
        var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(user);
        return scope;
    }

    /// <summary>Issues a token as the admin in a cookie session (with MFA by default), as the token UI does.</summary>
    public async Task<McpTokenIssued> IssueAsync(Guid adminId, bool readOnly = true, bool mfa = true, McpTokenLifetime lifetime = McpTokenLifetime.SevenDays)
    {
        await using var scope = Scope(await SessionAsync(adminId, mfa));
        return await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest("Build agent", lifetime, readOnly), Password, CancellationToken.None);
    }

    /// <summary>Revokes a token as its owner on this instance.</summary>
    public async Task RevokeAsync(Guid adminId, Guid tokenId)
    {
        await using var scope = Scope(await SessionAsync(adminId));
        await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().RevokeAsync(tokenId, CancellationToken.None);
    }

    public async Task<AdminAccount> RowAsync(Guid adminId)
    {
        await using var db = await Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.Admins.AsNoTracking().SingleAsync(a => a.Id == adminId);
    }

    public Task<T> InUnitAsync<T>(Func<AdminKitDbContext, CancellationToken, Task<T>> work) =>
        Services.GetRequiredService<AdminUnitOfWork>().ExecuteAsync(async ct =>
        {
            await using var db = await Services.GetRequiredService<AdminDbContextFactory>().CreateAsync(ct);
            return await work(db, ct);
        });

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }
}

/// <summary>The calls of the suite over a real SDK client.</summary>
internal static class Calls
{
    /// <summary>Calls a tool; the result and its JSON (the structured content, or the text).</summary>
    public static async Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(tool, args);
        var json = result.StructuredContent ?? JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement;
        return (result, json);
    }

    /// <summary>The <c>data</c> of a successful call; fails with the JSON of an error.</summary>
    public static async Task<JsonElement> DataAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.False(result.IsError ?? false, json.GetRawText());
        return json.GetProperty("data");
    }

    /// <summary>The error code of a refused call; fails when the call passed.</summary>
    public static async Task<string?> ErrorAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (result, json) = await CallAsync(client, tool, args);
        Assert.True(result.IsError ?? false, json.GetRawText());
        return json.GetProperty("error").GetProperty("code").GetString();
    }

    public static async Task<IReadOnlyList<string>> ToolNamesAsync(McpClient client) =>
        [.. (await client.ListToolsAsync()).Select(t => t.Name)];

    public static Dictionary<string, object?> GetRow(string entity, string id, bool reveal = false) =>
        new() { ["entity"] = entity, ["id"] = id, ["reveal_sensitive"] = reveal };

    public static Dictionary<string, object?> Search(string entity, int pageSize) =>
        new() { ["entity"] = entity, ["page_size"] = pageSize };

    /// <summary>A confirmed set of <see cref="KitHost.FlagKey"/> on a key with no stored row.</summary>
    public static Dictionary<string, object?> SetFlag(string value = "true") =>
        new() { ["key"] = KitHost.FlagKey, ["value"] = value, ["expected_version"] = 0, ["reason"] = "Ticket 42", ["confirm"] = true };

    public static Dictionary<string, object?> Update(string entity, string id, Dictionary<string, object?> changes, string? version) =>
        version is null
            ? new() { ["entity"] = entity, ["id"] = id, ["changes"] = changes, ["reason"] = "agent change", ["confirm"] = true }
            : new() { ["entity"] = entity, ["id"] = id, ["changes"] = changes, ["version"] = version, ["reason"] = "agent change", ["confirm"] = true };
}
