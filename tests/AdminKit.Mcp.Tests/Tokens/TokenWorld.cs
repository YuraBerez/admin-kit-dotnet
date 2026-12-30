using System.Net;
using System.Security.Claims;
using System.Text;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Tests;

/// <summary>A clock that moves only when a test moves it. Timers keep the real time.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public DateTimeOffset Now => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>Admins, roles and scopes on the database of a host, for the token tests.</summary>
internal static class TokenWorld
{
    public const string Password = "correct horse battery staple";

    public static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A SuperAdmin row with no password use and a token stamp.</summary>
    public static Task<Guid> SuperAdminAsync(IServiceProvider services, string? email = null) =>
        AdminAsync(services, email ?? $"super-{Guid.NewGuid():N}@example.com", [], superAdmin: true);

    /// <summary>
    /// An active admin with the password <see cref="Password"/> and a custom role with <paramref name="permissions"/>
    /// (no role when empty), or the SuperAdmin role.
    /// </summary>
    public static async Task<Guid> AdminAsync(IServiceProvider services, string email, string[] permissions, bool superAdmin = false, bool tokenStamp = true)
    {
        var id = Guid.CreateVersion7();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var hash = services.GetRequiredService<IAdminPasswordHasher>().Hash(Password);
        await InUnitAsync(services, async (db, ct) =>
        {
            db.Admins.Add(new AdminAccount
            {
                Id = id,
                Email = email,
                NormalizedEmail = email.ToUpperInvariant(),
                DisplayName = "Ada " + email[..4],
                PasswordHash = hash,
                PasswordChangedAt = now,
                SecurityStamp = AdminSecrets.CreateSecurityStamp(),
                TokenStamp = tokenStamp ? AdminSecrets.CreateSecurityStamp() : null,
                IsActive = true,
                CreatedAt = now,
                CreatedBy = "system:test",
                Version = 1,
            });
            Guid? roleId = superAdmin ? AdminBuiltInRoleIds.SuperAdmin : null;
            if (!superAdmin && permissions.Length > 0)
            {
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
                role.Permissions.AddRange(permissions.Select(p => new AdminRolePermission { RoleId = role.Id, Permission = p }));
                db.Roles.Add(role);
                roleId = role.Id;
            }

            await db.SaveChangesAsync(ct);
            if (roleId is { } r)
            {
                db.RoleAssignments.Add(new AdminRoleAssignment { AdminId = id, RoleId = r, AssignedAt = now, AssignedBy = "system:test" });
                await db.SaveChangesAsync(ct);
            }

            return true;
        });
        services.GetRequiredService<AdminPermissionCache>().Invalidate();
        return id;
    }

    /// <summary>The admin row as it is stored now.</summary>
    public static async Task<AdminAccount> RowAsync(IServiceProvider services, Guid adminId)
    {
        await using var db = await services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.Admins.AsNoTracking().SingleAsync(a => a.Id == adminId);
    }

    /// <summary>A cookie principal of the admin with its current security stamp.</summary>
    public static async Task<ClaimsPrincipal> CookieAsync(IServiceProvider services, Guid adminId, bool mfa = true, Guid? sessionId = null, DateTimeOffset? signedInAt = null)
    {
        var row = await RowAsync(services, adminId);
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        return AdminClaims.Create(adminId, row.DisplayName, row.Email, row.SecurityStamp, signedInAt ?? now, mfa, sessionId ?? Guid.NewGuid());
    }

    /// <summary>A scope with <paramref name="user"/> as the admin of the scope.</summary>
    public static AsyncServiceScope Scope(IServiceProvider services, ClaimsPrincipal user)
    {
        var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(user);
        return scope;
    }

    /// <summary>An HTTP context of the scope, for the services that take one (profile, sign-out).</summary>
    public static HttpContext Http(AsyncServiceScope scope, ClaimsPrincipal user) =>
        new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user };

    /// <summary>Issues a token as a cookie admin, with <paramref name="proof"/> (the password of an admin without MFA by default).</summary>
    public static async Task<McpTokenIssued> IssueAsync(IServiceProvider services, Guid adminId, bool mfa = true, McpTokenLifetime lifetime = McpTokenLifetime.SevenDays, bool readOnly = true, string name = "Build agent", string? proof = Password)
    {
        var user = await CookieAsync(services, adminId, mfa);
        await using var scope = Scope(services, user);
        return await scope.ServiceProvider.GetRequiredService<IMcpTokenService>().IssueAsync(new McpTokenRequest(name, lifetime, readOnly), proof, CancellationToken.None);
    }

    /// <summary>Enrolls a TOTP secret for the admin (MFA on) and returns the secret.</summary>
    public static async Task<byte[]> EnableTotpAsync(IServiceProvider services, Guid adminId)
    {
        var secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes);
        var protectedSecret = services.GetRequiredService<AdminTotpSecretProtector>().Protect(secret);
        await InUnitAsync(services, (db, ct) => db.Admins.Where(a => a.Id == adminId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.TotpSecret, protectedSecret).SetProperty(a => a.MfaEnabled, true), ct));
        return secret;
    }

    /// <summary>The TOTP code of the current time step of the host clock (plus <paramref name="steps"/>).</summary>
    public static string Code(IServiceProvider services, byte[] secret, int steps = 0) =>
        AdminTotp.ComputeCode(secret, AdminTotp.GetTimeStep(services.GetRequiredService<TimeProvider>().GetUtcNow()) + steps)
            .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    public static Task<T> InUnitAsync<T>(IServiceProvider services, Func<AdminKitDbContext, CancellationToken, Task<T>> work) =>
        services.GetRequiredService<AdminUnitOfWork>().ExecuteAsync(async ct =>
        {
            await using var db = await services.GetRequiredService<AdminDbContextFactory>().CreateAsync(ct);
            return await work(db, ct);
        });

    /// <summary>A POST of <c>tools/list</c> to the MCP endpoint with the header and the client address.</summary>
    public static async Task<HttpContext> CallAsync(McpHost host, string? authorization, IPAddress? ip = null)
    {
        const string body = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";
        return await host.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = McpHost.Endpoint;
            c.Request.ContentType = "application/json";
            c.Request.Headers.Accept = "application/json, text/event-stream";
            if (authorization is not null)
            {
                c.Request.Headers.Authorization = authorization;
            }

            c.Connection.RemoteIpAddress = ip ?? IPAddress.Parse("203.0.113.7");
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        });
    }

    public static Task<HttpContext> CallAsync(McpHost host, McpTokenIssued token, IPAddress? ip = null) => CallAsync(host, "Bearer " + token.Token, ip);

    /// <summary>The number of logged SQL commands whose text names <paramref name="table"/>.</summary>
    public static int Commands(McpHost host, string table, string? verb = null) =>
        host.Logs.Entries.Count(e => e.Category == "Microsoft.EntityFrameworkCore.Database.Command" && e.Level >= LogLevel.Information
            && e.Message.Contains("Executed DbCommand", StringComparison.Ordinal)
            && e.Message.Contains(table, StringComparison.Ordinal)
            && (verb is null || e.Message.Contains(verb, StringComparison.Ordinal)));

    /// <summary>A real-token host on a manual clock.</summary>
    public static Task<McpHost> StartAsync(
        ManualTime time,
        Action<AdminMcpOptions>? mcp = null,
        LogLevel minimumLevel = LogLevel.Information,
        string? connection = null,
        Action<IServiceCollection>? services = null) =>
        McpHost.StartAsync(mcp: mcp, realTokens: true, minimumLevel: minimumLevel, connection: connection, services: s =>
        {
            s.AddSingleton<TimeProvider>(time);
            services?.Invoke(s);
        });

    /// <summary>Runs the token authenticator of the host for one request with <paramref name="token"/>.</summary>
    public static async Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> AuthAsync(McpHost host, string token, IPAddress? ip = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Authorization = "Bearer " + token;
        http.Connection.RemoteIpAddress = ip ?? IPAddress.Parse("198.51.100.9");
        return await scope.ServiceProvider.GetRequiredService<IAdminMcpTokenAuthenticator>().AuthenticateAsync(http, CancellationToken.None);
    }

    /// <summary>The audit rows of an action.</summary>
    public static async Task<List<Audit.AdminAuditEntryRow>> AuditAsync(IServiceProvider services, string action)
    {
        await using var db = await services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.AuditEntries.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.Id).ToListAsync();
    }

    /// <summary>A connection string of a new database file in the temporary folder.</summary>
    public static string NewConnection() =>
        new SqliteConnectionStringBuilder { DataSource = Path.Combine(Path.GetTempPath(), $"adminkit-mcp-shared-{Guid.NewGuid():N}.db") }.ToString();
}
