using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests;

/// <summary>The cleanup job deletes the rows that ended more than 30 days ago.</summary>
public sealed class TokenCleanupTests
{
    [Fact]
    public async Task Rows_that_expired_or_were_revoked_more_than_30_days_ago_are_deleted_and_the_others_stay()
    {
        var time = new ManualTime(TokenWorld.Start);
        await using var host = await TokenWorld.StartAsync(time);
        var admin = await TokenWorld.AdminAsync(host.Services, "ada@example.com", [McpPermissions.Use]);
        var expired = await TokenWorld.IssueAsync(host.Services, admin, lifetime: McpTokenLifetime.OneDay);
        time.Advance(TimeSpan.FromSeconds(1));
        var revoked = await TokenWorld.IssueAsync(host.Services, admin, lifetime: McpTokenLifetime.ThirtyDays);
        await TokenAuthTests.RevokeAsync(host, admin, revoked.Id);
        time.Advance(TimeSpan.FromDays(30) + TimeSpan.FromHours(12));
        var recent = await TokenWorld.IssueAsync(host.Services, admin, lifetime: McpTokenLifetime.OneDay);
        var service = host.Services.GetRequiredService<McpTokenCleanupService>();

        Assert.Equal(1, await service.RunOnceAsync(default));
        Assert.Equal([expired.Id, recent.Id], await IdsAsync(host));

        time.Advance(TimeSpan.FromHours(13));
        Assert.Equal(1, await service.RunOnceAsync(default));
        Assert.Equal([recent.Id], await IdsAsync(host));
    }

    private static async Task<List<Guid>> IdsAsync(McpHost host)
    {
        await using var db = await host.Services.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        return await db.McpTokens.AsNoTracking().OrderBy(t => t.CreatedAt).Select(t => t.Id).ToListAsync();
    }
}
