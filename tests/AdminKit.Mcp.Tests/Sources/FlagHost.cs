using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using AdminKit.ToolSources;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AdminKit.Mcp.Tests.Sources;

/// <summary>What the tests change between two calls: the principal of the token.</summary>
internal sealed class TokenSwitch
{
    public bool Mfa { get; set; } = true;

    public bool ReadOnly { get; set; }

    public bool Revoked { get; set; }

    /// <summary>The database says the token is read only (it became read only after the list).</summary>
    public bool DbReadOnly { get; set; }
}

/// <summary>Signs in <see cref="McpHost.Token"/> as the admin of <see cref="Probe"/>, with the MFA claim and the read-only claim of <see cref="TokenSwitch"/>.</summary>
internal sealed class SwitchAuthenticator(Probe probe, TokenSwitch toggle) : IAdminMcpTokenAuthenticator
{
    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.Headers.Authorization.ToString() != "Bearer " + McpHost.Token)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, probe.AdminId.ToString()),
            new(ClaimTypes.Name, "Token admin"),
            new("adminkit:tid", probe.TokenId.ToString()),
            new("adminkit:via", "mcp"),
        ];
        if (toggle.Mfa)
        {
            claims.Add(new Claim("amr", "mfa"));
        }

        if (toggle.ReadOnly)
        {
            claims.Add(new Claim(AdminMcpClaims.ReadOnly, "true"));
        }

        var identity = new ClaimsIdentity(claims, "AdminKit");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AdminMcpAuthentication.Scheme)));
    }
}

/// <summary>The database re-check of the tests: passes, or refuses as revoked when <see cref="TokenSwitch.Revoked"/>.</summary>
internal sealed class SwitchCheck(TokenSwitch toggle) : IMcpTokenCheck
{
    public Task<McpTokenRefusal?> CheckAsync(ClaimsPrincipal user, McpTokenUse use, CancellationToken cancellationToken) =>
        Task.FromResult<McpTokenRefusal?>(toggle.Revoked ? McpTokenRefusal.Revoked : toggle.DbReadOnly ? McpTokenRefusal.ReadOnly : null);
}

/// <summary>A rule that warns, with text of the host that holds a marker.</summary>
internal sealed class MarkerWarnRule : IAdminFeatureFlagRule
{
    public const string Marker = "WARN-MARKER-Password=hunter2";

    public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
    {
        if (context.IsOn("Checkout:Risky"))
        {
            context.Warning("Checkout:Risky", Marker);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A rule that refuses a banner text, with text of the host that holds a marker.</summary>
internal sealed class MarkerErrorRule : IAdminFeatureFlagRule
{
    public const string Marker = "ERROR-MARKER-Server=db.internal.example";

    public ValueTask CheckAsync(AdminFeatureFlagRuleContext context, CancellationToken cancellationToken)
    {
        if (context.GetValue("Banner:Text") == "forbidden")
        {
            context.Error("Banner:Text", Marker);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>An in-process host with the flags module, the flag tools and the fake source.</summary>
internal static class FlagHost
{
    public const string Reason = "Ticket 42";

    public static async Task<McpHost> StartAsync(
        bool allowWrites = true,
        Action<AdminMcpOptions>? mcp = null,
        Action<IServiceCollection>? services = null,
        bool flags = true,
        bool dynamicKeys = false)
    {
        var host = await McpHost.StartAsync(
            adminWithConfiguration: flags
                ? (kit, configuration) => kit.AddFeatureFlags(configuration, f =>
                {
                    f.AddFlag("Checkout:NewFlow", d => d.Description = "The new checkout flow.");
                    f.AddFlag("Checkout:Needs");
                    f.AddFlag("Checkout:Risky");
                    f.AddInteger("Search:Limit", d => { d.Min = 1; d.Max = 50; d.Default = 10; });
                    f.AddString("Banner:Text");
                    f.Requires("Checkout:Needs", "Checkout:NewFlow");
                    f.AddRule<MarkerWarnRule>();
                    f.AddRule<MarkerErrorRule>();
                    if (dynamicKeys)
                    {
                        f.AllowDynamicKeys();
                    }
                })
                : null,
            mcp: m =>
            {
                m.FeatureFlags.AllowWrites = allowWrites && flags;
                mcp?.Invoke(m);
            },
            services: s =>
            {
                s.AddSingleton<SourceProbe>();
                s.AddSingleton<TokenSwitch>();
                s.AddSingleton<IAdminMcpToolSource, FakeSource>();
                s.AddScoped<IAdminMcpTokenAuthenticator, SwitchAuthenticator>();
                s.AddScoped<IMcpTokenCheck, SwitchCheck>();
                services?.Invoke(s);
            });
        return host;
    }

    /// <summary>Calls a tool through a raw POST (the body is sent as it is, so a duplicate property stays in it).</summary>
    public static async Task<JsonElement> RawCallAsync(McpHost host, string tool, string argumentsJson)
    {
        using var http = host.Client();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", McpHost.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, McpHost.Endpoint)
        {
            Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var data = text.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith("data:", StringComparison.Ordinal))?[5..].Trim() ?? text;
        return JsonDocument.Parse(data).RootElement.Clone();
    }

    /// <summary>The stored flag rows.</summary>
    public static async Task<List<(string Key, string Value, int Version)>> RowsAsync(McpHost host)
    {
        var rows = await host.Services.GetRequiredService<AdminKit.FeatureFlags.IFlagRowReader>().ReadAsync(CancellationToken.None);
        return [.. rows.Select(r => (r.Key, r.Value, r.Version))];
    }

    /// <summary>The <c>data</c> of a result, or the <c>error</c> code.</summary>
    public static async Task<(CallToolResult Result, JsonElement Json)> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null) =>
        await Pipeline.TestTools.CallAsync(client, tool, args);

    public static Dictionary<string, object?> Set(string key, string value, int version, bool confirm, bool? warnings = null, string reason = Reason)
    {
        var args = new Dictionary<string, object?> { ["key"] = key, ["value"] = value, ["expected_version"] = version, ["reason"] = reason, ["confirm"] = confirm };
        if (warnings is { } w)
        {
            args["confirm_warnings"] = w;
        }

        return args;
    }

    public static Dictionary<string, object?> Reset(string key, int version, bool confirm, bool? warnings = null)
    {
        var args = new Dictionary<string, object?> { ["key"] = key, ["expected_version"] = version, ["reason"] = Reason, ["confirm"] = confirm };
        if (warnings is { } w)
        {
            args["confirm_warnings"] = w;
        }

        return args;
    }
}
