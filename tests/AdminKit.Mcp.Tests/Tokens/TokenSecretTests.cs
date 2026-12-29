using System.Buffers.Text;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AdminKit.Mcp.Tests;

/// <summary>The token text, its body and its hash never reach a log line (at Trace), a failure message or an audit row.</summary>
public sealed partial class TokenSecretTests
{
    [Fact]
    public async Task No_log_line_failure_or_audit_row_has_the_token_or_its_hash()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time, minimumLevel: LogLevel.Trace);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var issued = await TokenWorld.IssueAsync(host.Services, admin, readOnly: false);
        var failures = new List<string?>();

        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Tests.Secret");
        LogIssued(logger, issued, issued);
        failures.Add(issued.ToString());
        failures.Add($"{issued}");
        failures.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", issued));
        Assert.Contains("Token = ***", issued.ToString(), StringComparison.Ordinal);
        Assert.Contains(issued.Prefix, issued.ToString(), StringComparison.Ordinal);

        await TokenWorld.CallAsync(host, issued);
        failures.Add((await TokenWorld.AuthAsync(host, issued.Token[..^1] + (issued.Token[^1] == 'A' ? 'B' : 'A'))).Failure?.Message);
        await TokenWorld.CallAsync(host, "Bearer " + issued.Token + "x");
        await TokenAuthTests.RevokeAsync(host, admin, issued.Id);
        await TokenWorld.CallAsync(host, issued);
        failures.Add((await TokenWorld.AuthAsync(host, issued.Token)).Failure?.Message);
        time.Advance(TimeSpan.FromDays(40));
        await host.Services.GetRequiredService<McpTokenCleanupService>().RunOnceAsync(default);

        var hash = McpTokenFormat.Hash(issued.Token);
        string[] secrets =
        [
            issued.Token,
            issued.Token["akmcp_".Length..],
            Convert.ToHexString(hash),
            Convert.ToHexStringLower(hash),
            Convert.ToBase64String(hash),
            Base64Url.EncodeToString(hash),
        ];
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        var audit = await db.AuditEntries.AsNoTracking().ToListAsync();
        var texts = host.Logs.Entries.Select(e => e.Message)
            .Concat(failures.Select(f => f ?? string.Empty))
            .Concat(audit.Select(a => string.Join('|', a.Action, a.TargetId, a.Before, a.After, a.Reason, a.ActorId, a.CorrelationId)))
            .ToList();

        Assert.Contains(host.Logs.Entries, e => e.Level == LogLevel.Trace || e.Level == LogLevel.Debug);
        Assert.NotEmpty(audit);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(texts, t => t.Contains(secret, StringComparison.Ordinal));
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Issued {Token} and {@Issued}")]
    private static partial void LogIssued(ILogger logger, McpTokenIssued token, McpTokenIssued issued);
}
