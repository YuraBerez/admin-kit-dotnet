using System.Buffers.Text;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tests.Pipeline;
using AdminKit.Mcp.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests.Tools;

/// <summary>Who the test token is and whether it is inside its MFA window (the window follows the fake clock).</summary>
internal sealed class AuditAuthState
{
    public Guid? AdminId { get; set; }

    public DateTimeOffset MfaUntil { get; set; } = DateTimeOffset.MaxValue;
}

/// <summary>A token authenticator that gives the <c>amr = mfa</c> claim only while the fake clock is inside <see cref="AuditAuthState.MfaUntil"/>.</summary>
internal sealed class AuditAuthenticator(Probe probe, AuditAuthState state, TimeProvider time) : IAdminMcpTokenAuthenticator
{
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.Headers.Authorization.ToString() != "Bearer " + McpHost.Token)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, (state.AdminId ?? probe.AdminId).ToString()),
            new(ClaimTypes.Name, "Token admin"),
            new("adminkit:tid", probe.TokenId.ToString()),
            new("adminkit:via", "mcp"),
        ];
        if (time.GetUtcNow() < state.MfaUntil)
        {
            claims.Add(new Claim("amr", "mfa"));
        }

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "AdminKit")), AdminMcpAuthentication.Scheme);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

/// <summary>A host with the audit tools, a fake clock, and helpers that seed audit rows at chosen times.</summary>
internal sealed class AuditWorld : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 30, TimeSpan.Zero);

    private AuditWorld(McpHost host, ManualTime time, AuditAuthState auth, McpClient client)
    {
        Host = host;
        Time = time;
        Auth = auth;
        Client = client;
    }

    public McpHost Host { get; }

    public ManualTime Time { get; }

    public AuditAuthState Auth { get; }

    public McpClient Client { get; }

    public static async Task<AuditWorld> StartAsync(Action<AdminMcpOptions>? mcp = null, Action<IServiceCollection>? services = null)
    {
        var time = new ManualTime(Start);
        var auth = new AuditAuthState();
        var host = await McpHost.StartAsync(
            mcp: mcp,
            services: s =>
            {
                s.AddSingleton<TimeProvider>(time);
                s.AddSingleton(auth);
                s.AddScoped<IAdminMcpTokenAuthenticator, AuditAuthenticator>();
                services?.Invoke(s);
            });
        return new AuditWorld(host, time, auth, await host.McpClientAsync(McpHost.Endpoint));
    }

    /// <summary>Seeds an entry at <paramref name="at"/> (module <c>seed</c>, action <c>seed.event</c>).</summary>
    public async Task<long> SeedAsync(DateTimeOffset at, Action<AdminAuditEntryRow>? tweak = null)
    {
        var row = new AdminAuditEntryRow
        {
            OccurredAt = at,
            ActorKind = "admin",
            ActorId = "actor-1",
            ActorName = "Ada",
            Action = "seed.event",
            Module = "seed",
            TargetType = "item",
            TargetId = "1",
            Outcome = "succeeded",
            CorrelationId = "corr-1",
        };
        tweak?.Invoke(row);
        await using var db = await Host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        db.AuditEntries.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    /// <summary>Calls <c>search_audit</c> for the seeded module by default (the call entries of the pipeline stay out).</summary>
    public async Task<(CallToolResult Result, JsonElement Json)> SearchAsync(Dictionary<string, object?>? args = null, bool seedOnly = true)
    {
        args ??= [];
        if (seedOnly && !args.ContainsKey("module"))
        {
            args["module"] = "seed";
        }

        return await TestTools.CallAsync(Client, "search_audit", args);
    }

    public Task<(CallToolResult Result, JsonElement Json)> GetAsync(long id) =>
        TestTools.CallAsync(Client, "get_audit_entry", new() { ["id"] = id });

    public static List<long> Ids(JsonElement json) => [.. json.GetProperty("data").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64())];

    public static string? Next(JsonElement json) => json.GetProperty("data").GetProperty("next_cursor").GetString();

    public Task<List<AdminAuditEntryRow>> CallEntriesAsync() => TestTools.AuditAsync(Host, McpAuditActions.ToolCall);

    public async Task<Guid> AdminAsync(params string[] permissions) =>
        await TokenWorld.AdminAsync(Host.Services, $"a{Guid.NewGuid():N}@example.com", permissions);

    public static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    public static string IsoTicks(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A cursor text from raw parts (any content), with the version prefix.</summary>
    public static string RawCursor(string text) => "a1." + Base64Url.EncodeToString(Encoding.ASCII.GetBytes(text));

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await Host.DisposeAsync();
    }
}
