using System.Security.Cryptography;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>The table <c>mcp_tokens</c> on one provider: every column, the unique hash and the cascade delete.</summary>
public abstract class McpTokenSuite(IAdminDatabase database)
{
    private static readonly DateTimeOffset Created = new(2026, 12, 29, 10, 15, 30, TimeSpan.Zero);

    [Fact]
    public async Task A_token_row_keeps_every_column()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var row = Token(admin);
        row.MfaUntil = Created.AddHours(8);
        row.LastUsedAt = Created.AddMinutes(5);
        row.LastUsedIp = "203.0.113.0";
        row.RevokedAt = Created.AddDays(1);
        row.RevokedBy = admin.ToString();

        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(row);
            return await c.SaveChangesAsync(ct);
        });

        await using var context = await host.ContextAsync();
        var read = await context.McpTokens.AsNoTracking().SingleAsync(t => t.Id == row.Id);
        Assert.Equal(admin, read.AdminId);
        Assert.Equal(row.Name, read.Name);
        Assert.Equal(row.TokenHash, read.TokenHash);
        Assert.Equal(row.Prefix, read.Prefix);
        Assert.Equal(row.SecurityStamp, read.SecurityStamp);
        Assert.True(read.ReadOnly);
        Assert.Equal(row.MfaUntil, read.MfaUntil);
        Assert.Equal(row.CreatedAt, read.CreatedAt);
        Assert.Equal(row.ExpiresAt, read.ExpiresAt);
        Assert.Equal(row.LastUsedAt, read.LastUsedAt);
        Assert.Equal(row.LastUsedIp, read.LastUsedIp);
        Assert.Equal(row.RevokedAt, read.RevokedAt);
        Assert.Equal(row.RevokedBy, read.RevokedBy);
    }

    [Fact]
    public async Task The_nullable_columns_take_null()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var row = Token(admin);
        row.ReadOnly = false;

        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(row);
            return await c.SaveChangesAsync(ct);
        });

        await using var context = await host.ContextAsync();
        var read = await context.McpTokens.AsNoTracking().SingleAsync();
        Assert.False(read.ReadOnly);
        Assert.Null(read.MfaUntil);
        Assert.Null(read.LastUsedAt);
        Assert.Null(read.LastUsedIp);
        Assert.Null(read.RevokedAt);
        Assert.Null(read.RevokedBy);
    }

    [Fact]
    public async Task A_duplicate_token_hash_is_refused()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var first = Token(admin);
        var second = Token(admin);
        second.TokenHash = first.TokenHash;
        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(first);
            return await c.SaveChangesAsync(ct);
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.Add(second);
            return await c.SaveChangesAsync(ct);
        }));

        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.McpTokens.CountAsync());
    }

    [Fact]
    public async Task The_delete_of_an_admin_deletes_its_tokens()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var admin = await host.CreateAdminAsync();
        var other = await host.CreateAdminAsync("other@example.com");
        await host.InUnitAsync(async (c, ct) =>
        {
            c.McpTokens.AddRange(Token(admin), Token(admin), Token(other));
            return await c.SaveChangesAsync(ct);
        });

        await host.InUnitAsync((c, ct) => c.Admins.Where(a => a.Id == admin).ExecuteDeleteAsync(ct));

        await using var context = await host.ContextAsync();
        Assert.Equal([other], await context.McpTokens.Select(t => t.AdminId).ToListAsync());
    }

    internal static AdminMcpToken Token(Guid admin) => new()
    {
        Id = Guid.CreateVersion7(),
        AdminId = admin,
        Name = "Agent on the build machine",
        TokenHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32)),
        Prefix = "akmcp_abcdef",
        SecurityStamp = "stamp-at-issue",
        ReadOnly = true,
        CreatedAt = Created,
        ExpiresAt = Created.AddDays(7),
    };
}
