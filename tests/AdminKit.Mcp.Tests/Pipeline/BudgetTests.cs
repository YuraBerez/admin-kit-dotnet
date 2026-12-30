using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>The row budget of each token and entity (ADR-0024, D8).</summary>
public sealed class BudgetTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_search_of_20_that_returns_3_charges_3()
    {
        var (budget, _, entity) = await Setup();
        var token = Guid.NewGuid();

        var lease = await budget.ReserveAsync(Grants.None, token, entity, 20, CancellationToken.None);
        Assert.Equal(20, budget.Used(token, entity.Key));
        lease.Settle(3);

        Assert.Equal(3, budget.Used(token, entity.Key));
        Assert.False(lease.Settle(3));
    }

    [Fact]
    public async Task More_rows_than_the_reservation_charge_the_reservation_and_throw()
    {
        var (budget, _, entity) = await Setup();
        var token = Guid.NewGuid();

        var lease = await budget.ReserveAsync(Grants.None, token, entity, 5, CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => lease.Settle(6));
        Assert.Equal(5, budget.Used(token, entity.Key));
    }

    [Fact]
    public async Task One_hundred_parallel_reserves_of_20_at_1000_pass_exactly_50()
    {
        var (budget, _, entity) = await Setup();
        var token = Guid.NewGuid();
        var passed = 0;

        await Parallel.ForAsync(0, 100, async (_, ct) =>
        {
            try
            {
                await budget.ReserveAsync(Grants.None, token, entity, 20, ct);
                Interlocked.Increment(ref passed);
            }
            catch (AdminMcpRefusal)
            {
            }
        });

        Assert.Equal(50, passed);
    }

    [Fact]
    public async Task The_refusal_has_rows_left_and_the_retry_time_of_the_oldest_minute_and_the_sliding_hour_frees_it()
    {
        var (budget, time, entity) = await Setup(rowsPerHour: 100);
        var token = Guid.NewGuid();
        (await budget.ReserveAsync(Grants.None, token, entity, 50, CancellationToken.None)).Settle(40);
        time.Advance(TimeSpan.FromMinutes(10));
        (await budget.ReserveAsync(Grants.None, token, entity, 50, CancellationToken.None)).Settle(50);

        var refusal = await Assert.ThrowsAsync<AdminMcpRefusal>(() => budget.ReserveAsync(Grants.None, token, entity, 20, CancellationToken.None));

        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, refusal.Code);
        Assert.Equal(10, refusal.RowsLeft);

        // The 40 rows of minute 0 leave the ring of 61 minutes at 61:00.
        Assert.Equal(Start + TimeSpan.FromMinutes(61), refusal.RetryAt);
        time.Advance(TimeSpan.FromMinutes(50));
        await Assert.ThrowsAsync<AdminMcpRefusal>(() => budget.ReserveAsync(Grants.None, token, entity, 20, CancellationToken.None));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(50, budget.Used(token, entity.Key));
        (await budget.ReserveAsync(Grants.None, token, entity, 20, CancellationToken.None)).Settle(0);
    }

    [Fact]
    public async Task A_block_by_pending_rows_only_retries_in_5_seconds()
    {
        var (budget, time, entity) = await Setup(rowsPerHour: 50);
        var token = Guid.NewGuid();
        var open = await budget.ReserveAsync(Grants.None, token, entity, 50, CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<AdminMcpRefusal>(() => budget.ReserveAsync(Grants.None, token, entity, 1, CancellationToken.None));

        Assert.Equal(time.Now + TimeSpan.FromSeconds(5), refusal.RetryAt);
        Assert.Equal(0, refusal.RowsLeft);
        open.Settle(0);
    }

    [Fact]
    public async Task The_export_permission_gives_no_limit_and_another_token_or_entity_has_its_own_budget()
    {
        var (budget, _, entity) = await Setup(rowsPerHour: 50);
        var token = Guid.NewGuid();

        for (var i = 0; i < 5; i++)
        {
            var lease = await budget.ReserveAsync(new Grants(entity.Permission("export")), token, entity, 50, CancellationToken.None);
            Assert.True(lease.Unlimited);
            lease.Settle(50);
        }

        Assert.Equal(0, budget.Used(token, entity.Key));
        (await budget.ReserveAsync(Grants.None, token, entity, 50, CancellationToken.None)).Settle(50);
        (await budget.ReserveAsync(Grants.None, Guid.NewGuid(), entity, 50, CancellationToken.None)).Settle(50);
        await Assert.ThrowsAsync<AdminMcpRefusal>(() => budget.ReserveAsync(Grants.None, token, entity, 1, CancellationToken.None));
    }

    [Fact]
    public async Task A_lease_left_open_after_a_success_is_charged_in_full_and_after_a_failure_with_0()
    {
        var (budget, _, entity) = await Setup();
        var token = Guid.NewGuid();
        var success = new AdminMcpCallState();
        var failure = new AdminMcpCallState();
        success.Start(token, Guid.NewGuid(), new System.Security.Claims.ClaimsPrincipal(), "t", AdminMcpToolKind.Read);
        failure.Start(token, Guid.NewGuid(), new System.Security.Claims.ClaimsPrincipal(), "t", AdminMcpToolKind.Read);
        success.Track(await budget.ReserveAsync(Grants.None, token, entity, 20, CancellationToken.None));
        failure.Track(await budget.ReserveAsync(Grants.None, token, entity, 30, CancellationToken.None));
        var settled = await budget.ReserveAsync(Grants.None, token, entity, 10, CancellationToken.None);
        settled.Settle(2);
        success.Track(settled);

        Assert.Equal(1, success.SettleOpen(succeeded: true));
        Assert.Equal(1, failure.SettleOpen(succeeded: false));
        Assert.Equal(22, budget.Used(token, entity.Key));
        Assert.Throws<InvalidOperationException>(() => success.Start(token, Guid.NewGuid(), new System.Security.Claims.ClaimsPrincipal(), "t", AdminMcpToolKind.Read));
        Assert.Throws<InvalidOperationException>(() => new AdminMcpCallState().Require());
    }

    private static async Task<(McpRowBudget Budget, ManualTime Time, AdminEntity Entity)> Setup(int rowsPerHour = 1000)
    {
        var time = new ManualTime(Start);
        var budget = new McpRowBudget(new AdminMcpOptions { RowBudgetPerHour = rowsPerHour }, time);
        var entity = await Entities.ProductsAsync();
        return (budget, time, entity);
    }

    [Fact]
    public async Task A_partial_fit_reserves_what_is_left_between_min_and_max()
    {
        var (budget, _, entity) = await Setup(rowsPerHour: 50);
        var token = Guid.NewGuid();
        (await budget.ReserveAsync(Grants.None, token, entity, 40, CancellationToken.None)).Settle(40);

        var lease = await budget.ReserveAsync(Grants.None, token, entity, 1, 41, CancellationToken.None);

        Assert.Equal(10, lease.MaxRows);
        Assert.Equal(50, budget.Used(token, entity.Key));
        lease.Settle(4);
        Assert.Equal(44, budget.Used(token, entity.Key));
        var full = await budget.ReserveAsync(Grants.None, Guid.NewGuid(), entity, 1, 41, CancellationToken.None);
        Assert.Equal(41, full.MaxRows);
    }

    [Fact]
    public async Task A_partial_fit_below_min_is_refused_with_rows_left_and_export_is_unlimited()
    {
        var (budget, _, entity) = await Setup(rowsPerHour: 50);
        var token = Guid.NewGuid();
        (await budget.ReserveAsync(Grants.None, token, entity, 50, CancellationToken.None)).Settle(48);

        var refusal = await Assert.ThrowsAsync<AdminMcpRefusal>(() => budget.ReserveAsync(Grants.None, token, entity, 3, 41, CancellationToken.None));
        var export = await budget.ReserveAsync(new Grants(entity.Permission("export")), token, entity, 1, 41, CancellationToken.None);

        Assert.Equal(2, refusal.RowsLeft);
        Assert.True(export.Unlimited);
        Assert.Equal(41, export.MaxRows);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => budget.ReserveAsync(Grants.None, token, entity, 5, 4, CancellationToken.None));
    }
}

/// <summary>An authorization with a fixed set of permissions.</summary>
internal sealed class Grants(params string[] permissions) : IAdminAuthorization
{
    public static readonly Grants None = new();

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(permissions.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        permissions.Contains(permission) ? Task.CompletedTask : throw new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
}

/// <summary>The registered test entities, from a provider that is never started.</summary>
internal static class Entities
{
    private static readonly Lazy<AdminEntity> Products = new(() =>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopDb>(o => Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions.UseSqlite(o, "Data Source=unused.db"));
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddShop();
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<AdminEntityCatalog>().Find("products")!;
    });

    public static Task<AdminEntity> ProductsAsync() => Task.FromResult(Products.Value);
}
