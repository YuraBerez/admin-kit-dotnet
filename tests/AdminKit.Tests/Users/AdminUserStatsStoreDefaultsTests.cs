using AdminKit.Users;

namespace AdminKit.Tests.Users;

/// <summary>The default members of <see cref="IAdminUserStatsStore"/> for a store that only has the single-range counts.</summary>
public sealed class AdminUserStatsStoreDefaultsTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_default_range_counts_call_the_single_range_members_in_order()
    {
        var store = new SingleRangeStore();
        IAdminUserStatsStore asInterface = store;
        AdminTimeRange[] ranges = [new(Day, Day.AddDays(2)), new(Day.AddDays(1), Day.AddDays(2)), new(Day.AddDays(5), Day)];

        var created = await asInterface.CountCreatedRangesAsync(ranges, default);
        var active = await asInterface.CountActiveRangesAsync(ranges, default);

        Assert.Equal([2L, 1L, 0L], created);
        Assert.Equal([1L, 1L, 0L], active);
        Assert.Equal(ranges.Select(r => ("created", r.Since, r.Before)).Concat(ranges.Select(r => ("active", r.Since, r.Before))), store.Calls);
    }

    [Fact]
    public async Task The_default_range_counts_equal_the_single_calls()
    {
        IAdminUserStatsStore store = new SingleRangeStore();
        AdminTimeRange[] ranges = [new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue), new(Day, Day.AddDays(1))];

        var created = await store.CountCreatedRangesAsync(ranges, default);

        Assert.Equal(await Task.WhenAll(ranges.Select(r => store.CountCreatedAsync(r.Since, r.Before, default))), created);
    }

    [Fact]
    public async Task The_default_range_counts_of_no_ranges_are_empty_and_a_null_list_throws()
    {
        IAdminUserStatsStore store = new SingleRangeStore();

        Assert.Empty(await store.CountCreatedRangesAsync([], default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.CountActiveRangesAsync(null!, default));
    }

    private sealed class SingleRangeStore : IAdminUserStatsStore
    {
        private readonly DateTimeOffset[] _created = [Day, Day.AddDays(1)];
        private readonly DateTimeOffset[] _signIns = [Day.AddDays(1).AddHours(3)];

        public List<(string Kind, DateTimeOffset Since, DateTimeOffset Before)> Calls { get; } = [];

        public AdminUserStatsParts Supported => AdminUserStatsParts.Created | AdminUserStatsParts.LastSignIn;

        public Task<long> CountCreatedAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
        {
            Calls.Add(("created", since, before));
            return Task.FromResult(_created.LongCount(d => d >= since && d < before));
        }

        public Task<long> CountActiveAsync(DateTimeOffset since, DateTimeOffset before, CancellationToken cancellationToken)
        {
            Calls.Add(("active", since, before));
            return Task.FromResult(_signIns.LongCount(d => d >= since && d < before));
        }

        public Task<IReadOnlyList<AdminDayCount>> CountCreatedPerDayAsync(DateOnly firstDay, int days, TimeZoneInfo zone, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<long> CountBlockedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<long> CountUnconfirmedEmailAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<AdminUserSummary>> LatestCreatedAsync(int count, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
