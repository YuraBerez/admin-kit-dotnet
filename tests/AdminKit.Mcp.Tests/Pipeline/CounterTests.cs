using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tests.Pipeline;

/// <summary>The sliding counters of the call limit and the write limit (ADR-0024, "Rate limits").</summary>
public sealed class CounterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_121st_call_in_a_minute_is_refused_with_the_exact_wait_until_the_oldest_bucket_leaves()
    {
        var time = new ManualTime(Start);
        var limits = new McpCallLimits(new AdminMcpOptions(), time);
        var token = Guid.NewGuid();
        for (var i = 0; i < 120; i++)
        {
            Assert.True(limits.TryCall(token, out _));
            if (i == 59)
            {
                time.Advance(TimeSpan.FromSeconds(10));
            }
        }

        // 60 calls in bucket 0, 60 in bucket 10; now is 10.0 s. Bucket 0 leaves the ring of 61 at 61.0 s.
        Assert.False(limits.TryCall(token, out var wait));
        Assert.Equal(TimeSpan.FromSeconds(51), wait);
        Assert.Equal(51, McpSlidingCounter.Seconds(wait));
        Assert.True(limits.TryCall(Guid.NewGuid(), out _));

        time.Advance(TimeSpan.FromSeconds(50.5));
        Assert.False(limits.TryCall(token, out wait));
        Assert.Equal(1, McpSlidingCounter.Seconds(wait));
        time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.True(limits.TryCall(token, out _));
    }

    [Fact]
    public void A_burst_at_0_9_s_and_one_at_60_0_s_never_give_more_than_the_limit_in_60_s()
    {
        var time = new ManualTime(Start);
        var limits = new McpCallLimits(new AdminMcpOptions(), time);
        var token = Guid.NewGuid();
        time.Advance(TimeSpan.FromSeconds(0.9));
        for (var i = 0; i < 120; i++)
        {
            Assert.True(limits.TryCall(token, out _));
        }

        time.Advance(TimeSpan.FromSeconds(59.1));
        Assert.False(limits.TryCall(token, out var wait));
        Assert.Equal(TimeSpan.FromSeconds(1), wait);

        time.Advance(TimeSpan.FromSeconds(1));
        var second = 0;
        while (limits.TryCall(token, out _))
        {
            second++;
        }

        // 61.0 s - 0.9 s = 60.1 s between the bursts.
        Assert.Equal(120, second);
    }

    [Fact]
    public void Calls_spread_over_window_edges_never_pass_the_limit_in_any_60_s()
    {
        var time = new ManualTime(Start);
        var counter = new McpSlidingCounter<int>(time, TimeSpan.FromSeconds(1), 60);
        var passed = new List<DateTimeOffset>();
        for (var step = 0; step < 4000; step++)
        {
            time.Advance(TimeSpan.FromMilliseconds(97));
            for (var i = 0; i < 3; i++)
            {
                if (counter.TryTake(1, 120, 1, out _))
                {
                    passed.Add(time.Now);
                }
            }
        }

        for (var i = 0; i < passed.Count; i++)
        {
            var inWindow = passed.Skip(i).TakeWhile(t => t - passed[i] < TimeSpan.FromSeconds(60)).Count();
            Assert.True(inWindow <= 120, $"{inWindow} calls in 60 s from {passed[i]:O}");
        }

        Assert.True(passed.Count > 120 * 5);
    }

    [Fact]
    public async Task Two_hundred_parallel_takes_pass_exactly_the_limit()
    {
        var time = new ManualTime(Start);
        var limits = new McpCallLimits(new AdminMcpOptions(), time);
        var token = Guid.NewGuid();
        var passed = 0;

        await Parallel.ForAsync(0, 200, (_, _) =>
        {
            if (limits.TryCall(token, out _))
            {
                Interlocked.Increment(ref passed);
            }

            return ValueTask.CompletedTask;
        });

        Assert.Equal(120, passed);
    }

    [Fact]
    public void The_write_limit_is_its_own_counter_with_its_own_number()
    {
        var time = new ManualTime(Start);
        var options = new AdminMcpOptions();
        options.RateLimits.WriteCallsPerMinute = 3;
        var limits = new McpCallLimits(options, time);
        var token = Guid.NewGuid();

        Assert.True(limits.TryWrite(token, out _));
        Assert.True(limits.TryWrite(token, out _));
        Assert.True(limits.TryWrite(token, out _));
        Assert.False(limits.TryWrite(token, out var wait));
        Assert.Equal(TimeSpan.FromSeconds(61), wait);
        Assert.True(limits.TryCall(token, out _));
    }

    [Fact]
    public void The_cleanup_removes_only_idle_keys()
    {
        var time = new ManualTime(Start);
        var limits = new McpCallLimits(new AdminMcpOptions(), time);
        Assert.True(limits.TryCall(Guid.NewGuid(), out _));
        time.Advance(TimeSpan.FromSeconds(30));
        var busy = Guid.NewGuid();
        Assert.True(limits.TryCall(busy, out _));

        time.Advance(TimeSpan.FromSeconds(31.5));
        limits.Cleanup();

        Assert.Equal(1, limits.Keys);
    }

    [Fact]
    public async Task A_take_that_races_the_cleanup_is_never_lost()
    {
        var time = new ManualTime(Start);
        var counter = new McpSlidingCounter<int>(time, TimeSpan.FromSeconds(1), 60);
        using var stop = new CancellationTokenSource();
        var cleaner = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                counter.Cleanup();
            }
        });

        var taken = 0;
        await Parallel.ForAsync(0, 2000, (_, _) =>
        {
            if (counter.TryTake(7, int.MaxValue, 1, out _))
            {
                Interlocked.Increment(ref taken);
            }

            return ValueTask.CompletedTask;
        });
        await stop.CancelAsync();
        await cleaner;

        Assert.Equal(2000, taken);
        Assert.Equal(2000, counter.Used(7));
    }

    [Fact]
    public void A_reservation_counts_as_pending_until_it_settles_and_a_key_with_pending_is_not_cleaned()
    {
        var time = new ManualTime(Start);
        var counter = new McpSlidingCounter<int>(time, TimeSpan.FromMinutes(1), 60);

        var first = counter.TryReserve(1, 100, 60, TimeSpan.FromSeconds(5));
        var second = counter.TryReserve(1, 100, 60, TimeSpan.FromSeconds(5));
        counter.Cleanup();

        Assert.True(first.Ok);
        Assert.False(second.Ok);
        Assert.Equal(40, second.Left);
        Assert.Equal(TimeSpan.FromSeconds(5), second.RetryAfter);
        Assert.Equal(1, counter.Count);

        counter.Settle(first.Entry!, 60, 10);
        Assert.Equal(10, counter.Used(1));
    }
}
