using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>
/// <see cref="IAdminUserStatsStore"/> of the Identity adapter on a real database: range edges,
/// null dates, the type filter, the parts that the mapping allows, day buckets in a time zone, and
/// the latest users (docs/plans/user-stats.md). The suite runs on PostgreSQL, SQL Server and SQLite.
/// </summary>
public abstract class StatsTests(IStatsDatabase database) : IAsyncLifetime
{
    private static readonly DateTimeOffset From = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    private string _cs = string.Empty;
    private IdentityHost _host = null!;

    public async Task InitializeAsync()
    {
        _cs = await database.CreateAsync();
        _host = IdentityHost.Create(
            _cs,
            services =>
            {
                services.AddDbContext<StatsDbContext>(o => database.UseHost(o, _cs));
                services.AddIdentityCore<StatsUser>().AddEntityFrameworkStores<StatsDbContext>();
            },
            b => b
                .AddIdentityUsers<StatsUser>("customer", u => u.Kind == "customer", o =>
                {
                    o.Type.DisplayName = "Customers";
                    o.CreatedAt = u => u.CreatedAt;
                    o.LastSignInAt = u => u.LastSignInAt;
                })
                .AddIdentityUsers<StatsUser>("partner", u => u.Kind == "partner", o =>
                {
                    o.Type.DisplayName = "Partners";
                    o.CreatedAt = u => u.CreatedAt;
                })
                .AddIdentityUsers<StatsUser>("plain", u => u.Kind == "plain", o => o.Type.DisplayName = "Plain"),
            database: o => database.UseAdminKit(o, _cs));
        await _host.SeedAsync<StatsDbContext>(Seed);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        database.Release();
        (database as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task A_range_compares_DateTimeOffset_in_the_database()
    {
        // The first check of the suite: SQLite stores a DateTimeOffset as text and cannot compare it
        // without a value converter, so prove that a range comparison and a projection work on every
        // provider (the SQLite model of StatsDbContext has the converter).
        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<StatsDbContext>().Users.AsNoTracking();

        var inside = await users.Where(u => u.Kind == "customer" && u.CreatedAt >= From && u.CreatedAt < To).Select(u => u.Id).ToListAsync();
        var dates = await users.Where(u => u.Kind == "customer" && u.CreatedAt >= From && u.CreatedAt < To).Select(u => u.CreatedAt).ToListAsync();

        Assert.Equal(["c-at-from", "c-inside"], inside.Order(StringComparer.Ordinal));
        Assert.Contains(From, dates);
        Assert.Contains(From.AddDays(1).AddHours(12).AddMilliseconds(500), dates);
    }

    [Fact]
    public async Task Supported_follows_the_mapped_expressions()
    {
        Assert.Equal(AdminUserStatsParts.Created | AdminUserStatsParts.LastSignIn | AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation, (await StatsValue("customer", s => s.Supported)));
        Assert.Equal(AdminUserStatsParts.Created | AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation, (await StatsValue("partner", s => s.Supported)));
        Assert.Equal(AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation, (await StatsValue("plain", s => s.Supported)));
    }

    [Fact]
    public async Task A_part_that_is_not_supported_throws()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("plain", s => s.CountCreatedAsync(From, To, default)));
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("plain", s => s.CountCreatedPerDayAsync(new DateOnly(2026, 12, 1), 3, TimeZoneInfo.Utc, default)));
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("plain", s => s.LatestCreatedAsync(5, default)));
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("partner", s => s.CountActiveAsync(From, To, default)));
    }

    [Fact]
    public async Task Created_counts_a_row_at_the_start_and_not_at_the_end()
    {
        // c-at-from (at From) and c-inside count; c-at-to (at To), c-before and c-null do not; the partner row is another type.
        Assert.Equal(2, await Stats("customer", s => s.CountCreatedAsync(From, To, default)));
        Assert.Equal(1, await Stats("partner", s => s.CountCreatedAsync(From, To, default)));
    }

    [Fact]
    public async Task Created_all_time_skips_a_user_without_a_date()
    {
        Assert.Equal(10, await Stats("customer", s => s.CountCreatedAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, default)));
    }

    [Fact]
    public async Task Active_counts_the_last_sign_in_in_the_range()
    {
        Assert.Equal(2, await Stats("customer", s => s.CountActiveAsync(From, To, default))); // At From counts, at To does not, null does not.
        Assert.Equal(1, await Stats("customer", s => s.CountActiveAsync(To, To.AddDays(1), default))); // Only the user at To.
    }

    [Fact]
    public async Task Range_counts_match_the_single_counts_in_one_call()
    {
        AdminTimeRange[] ranges = [new(From, To), new(To, To.AddDays(1)), new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue), new(To, From)];

        Assert.Equal([2, 1, 10, 0], await Stats("customer", s => s.CountCreatedRangesAsync(ranges, default)));
        Assert.Equal([2, 1], (await Stats("customer", s => s.CountActiveRangesAsync(ranges, default))).Take(2));
        Assert.Equal([1], await Stats("partner", s => s.CountCreatedRangesAsync([new(From, To)], default)));
        Assert.Empty(await Stats("customer", s => s.CountCreatedRangesAsync([], default)));
    }

    [Fact]
    public async Task Range_counts_equal_the_single_range_calls_for_the_same_ranges()
    {
        AdminTimeRange[] ranges = [new(From, To), new(To, To.AddDays(1)), new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue), new(To, From), new(From, From)];

        foreach (var key in new[] { "customer", "partner" })
        {
            var created = await Stats(key, s => s.CountCreatedRangesAsync(ranges, default));
            // The partner type maps no last sign-in, so only the customer type has active counts.
            var active = key == "customer" ? await Stats(key, s => s.CountActiveRangesAsync(ranges, default)) : null;
            foreach (var (range, i) in ranges.Select((r, i) => (r, i)))
            {
                Assert.Equal(await Stats(key, s => s.CountCreatedAsync(range.Since, range.Before, default)), created[i]);
                if (active is not null)
                {
                    Assert.Equal(await Stats(key, s => s.CountActiveAsync(range.Since, range.Before, default)), active[i]);
                }
            }
        }
    }

    [Fact]
    public async Task More_ranges_than_one_pass_holds_are_counted_in_chunks()
    {
        var ranges = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? new AdminTimeRange(From, To) : new AdminTimeRange(To, To.AddDays(1))).ToList();

        var counts = await Stats("customer", s => s.CountCreatedRangesAsync(ranges, default));

        Assert.Equal(ranges.Select((r, i) => i % 2 == 0 ? 2L : 1L), counts);
    }

    [Fact]
    public async Task Range_counts_of_a_part_that_is_not_supported_throw()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("plain", s => s.CountCreatedRangesAsync([new(From, To)], default)));
        await Assert.ThrowsAsync<NotSupportedException>(() => Stats("partner", s => s.CountActiveRangesAsync([new(From, To)], default)));
    }

    [Fact]
    public async Task Blocked_counts_a_block_and_not_a_timed_lockout()
    {
        // b-block is blocked; b-timed ends in a year; b-disabled has LockoutEnabled false.
        Assert.Equal(1, await Stats("customer", s => s.CountBlockedAsync(default)));
        Assert.Equal(0, await Stats("partner", s => s.CountBlockedAsync(default)));
    }

    [Fact]
    public async Task Unconfirmed_email_counts_only_an_address_that_is_not_confirmed()
    {
        // The confirmed user and the user without an email are not counted.
        Assert.Equal(14, await Stats("customer", s => s.CountUnconfirmedEmailAsync(default)));
        Assert.Equal(1, await Stats("partner", s => s.CountUnconfirmedEmailAsync(default)));
    }

    [Fact]
    public async Task Per_day_buckets_follow_the_zone_across_the_end_of_summer_time()
    {
        // Kyiv leaves summer time on 2026-10-25 (that day has 25 hours).
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

        var days = await Stats("customer", s => s.CountCreatedPerDayAsync(new DateOnly(2026, 10, 24), 4, kyiv, default));

        Assert.Equal(
            [
                new AdminDayCount(new DateOnly(2026, 10, 24), 1),
                new AdminDayCount(new DateOnly(2026, 10, 25), 2),
                new AdminDayCount(new DateOnly(2026, 10, 26), 2),
                new AdminDayCount(new DateOnly(2026, 10, 27), 0),
            ],
            days);
    }

    [Fact]
    public async Task Per_day_buckets_in_utc()
    {
        var days = await Stats("customer", s => s.CountCreatedPerDayAsync(new DateOnly(2026, 10, 24), 3, TimeZoneInfo.Utc, default));

        Assert.Equal([2L, 2L, 1L], days.Select(d => d.Count));
        Assert.Equal(new DateOnly(2026, 10, 24), days[0].Day);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    public async Task Per_day_needs_one_to_62_days(int count) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Stats("customer", s => s.CountCreatedPerDayAsync(new DateOnly(2026, 12, 1), count, TimeZoneInfo.Utc, default)));

    [Fact]
    public async Task Per_day_needs_a_zone() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => Stats("customer", s => s.CountCreatedPerDayAsync(new DateOnly(2026, 12, 1), 3, null!, default)));

    [Fact]
    public async Task Latest_is_newest_first_and_skips_a_user_without_a_date()
    {
        var latest = await Stats("customer", s => s.LatestCreatedAsync(3, default));

        Assert.Equal(["c-at-to", "c-inside", "c-at-from"], latest.Select(u => u.Id));
        Assert.Equal("c-at-to@example.com", latest[0].Email);
        Assert.Equal(To, latest[0].CreatedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(51)]
    public async Task Latest_needs_one_to_50(int count) =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Stats("customer", s => s.LatestCreatedAsync(count, default)));

    [Fact]
    public async Task A_cancelled_call_throws()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Stats("customer", s => s.CountBlockedAsync(cancelled.Token)));
    }

    [Fact]
    public async Task A_store_with_the_stats_is_a_user_store_of_the_type()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        Assert.IsAssignableFrom<IAdminUserStatsStore>(scope.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>("customer"));
    }

    private async Task<T> Stats<T>(string key, Func<IAdminUserStatsStore, Task<T>> call) =>
        await _host.WithStoreAsync(key, s => call((IAdminUserStatsStore)s));

    private async Task<T> StatsValue<T>(string key, Func<IAdminUserStatsStore, T> read) =>
        await _host.WithStoreAsync(key, s => Task.FromResult(read((IAdminUserStatsStore)s)));

    private static StatsUser User(string id, string kind = "customer", DateTimeOffset? createdAt = null, bool confirmed = false, string? email = "")
    {
        return new StatsUser
        {
            Id = id,
            UserName = id,
            NormalizedUserName = id.ToUpperInvariant(),
            Email = email == string.Empty ? id + "@example.com" : email,
            NormalizedEmail = (email == string.Empty ? id + "@example.com" : email)?.ToUpperInvariant(),
            EmailConfirmed = confirmed,
            Kind = kind,
            CreatedAt = createdAt,
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            LockoutEnabled = true,
        };
    }

    /// <summary>
    /// Customers: four with a date around the range (at From, inside, at To, before From), one without a date, three
    /// blocked or locked, six for the DST test (UTC instants), one confirmed, one without an email.
    /// </summary>
    private static void Seed(StatsDbContext db)
    {
        var atFrom = User("c-at-from", createdAt: From);
        atFrom.LastSignInAt = From;
        var inside = User("c-inside", createdAt: From.AddDays(1).AddHours(12).AddMilliseconds(500));
        inside.LastSignInAt = To.AddSeconds(-1);
        var atTo = User("c-at-to", createdAt: To);
        atTo.LastSignInAt = To;
        var before = User("c-before", createdAt: From.AddSeconds(-1));
        before.LastSignInAt = From.AddSeconds(-1);
        var nullDate = User("c-null");
        var blocked = User("b-block");
        blocked.LockoutEnd = DateTimeOffset.MaxValue;
        var timed = User("b-timed");
        timed.LockoutEnd = new DateTimeOffset(2027, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var disabled = User("b-disabled");
        disabled.LockoutEnabled = false;
        disabled.LockoutEnd = DateTimeOffset.MaxValue;
        var confirmed = User("e-confirmed", confirmed: true);
        var noEmail = User("e-none", email: null);
        db.Users.AddRange(atFrom, inside, atTo, before, nullDate, blocked, timed, disabled, confirmed, noEmail);

        // Kyiv days (UTC+3 until 2026-10-25 04:00 local, then UTC+2). Day 23 and day 27 are out of the window of the test.
        foreach (var (id, utc) in new (string, DateTimeOffset)[]
        {
            ("k-23", new(2026, 10, 23, 20, 59, 59, TimeSpan.Zero)),
            ("k-24a", new(2026, 10, 24, 20, 59, 59, TimeSpan.Zero)),
            ("k-25a", new(2026, 10, 24, 21, 0, 0, TimeSpan.Zero)),
            ("k-25b", new(2026, 10, 25, 21, 59, 59, TimeSpan.Zero)),
            ("k-26a", new(2026, 10, 25, 22, 0, 0, TimeSpan.Zero)),
            ("k-26b", new(2026, 10, 26, 21, 59, 59, TimeSpan.Zero)),
        })
        {
            db.Users.Add(User(id, createdAt: utc));
        }

        db.Users.Add(User("p-inside", "partner", From.AddHours(5)));
        db.Users.Add(User("x-plain", "plain", From.AddHours(5)));
    }
}

[Collection(PostgresDatabases.Name)]
public sealed class PostgresStatsTests(PostgresFixture postgres) : StatsTests(new PostgresStatsDatabase(postgres));

[Collection(SqlServerDatabases.Name)]
public sealed class SqlServerStatsTests(SqlServerFixture server) : StatsTests(new SqlServerStatsDatabase(server));

public sealed class SqliteStatsTests : StatsTests
{
    public SqliteStatsTests()
        : base(new SqliteStatsDatabase())
    {
    }
}
