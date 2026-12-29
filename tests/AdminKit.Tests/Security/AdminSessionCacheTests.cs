using AdminKit.Security;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.Tests.Security;

public sealed class AdminSessionCacheTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
    private readonly Guid _id = Guid.NewGuid();
    private readonly Guid _admin = Guid.NewGuid();

    [Fact]
    public void An_answer_stays_for_the_lifetime_then_expires()
    {
        var cache = new AdminSessionCache(_time);
        cache.Store(_id, _admin, true, cache.Generation);

        Assert.True(cache.TryGet(_id, _admin, out var active) && active);
        _time.Advance(AdminSessionCache.Lifetime + TimeSpan.FromMilliseconds(1));
        Assert.False(cache.TryGet(_id, _admin, out _));
    }

    [Fact]
    public void Forget_drops_the_answer_and_a_read_that_started_before_it_cannot_store_its_old_answer()
    {
        var cache = new AdminSessionCache(_time);
        var generation = cache.Generation;
        cache.Store(_id, _admin, true, generation);

        cache.Forget([_id]);
        cache.Store(_id, _admin, true, generation);

        Assert.False(cache.TryGet(_id, _admin, out _));
    }

    [Fact]
    public void Expired_answers_are_pruned_when_the_cache_grows()
    {
        var cache = new AdminSessionCache(_time);
        for (var i = 0; i < 1100; i++)
        {
            cache.Store(Guid.NewGuid(), _admin, true, cache.Generation);
        }

        _time.Advance(AdminSessionCache.Lifetime + TimeSpan.FromSeconds(1));
        cache.Store(_id, _admin, false, cache.Generation);

        Assert.True(cache.TryGet(_id, _admin, out var active) && !active);
    }

    [Fact]
    public void An_answer_is_kept_per_session_and_admin_pair()
    {
        var cache = new AdminSessionCache(_time);
        cache.Store(_id, _admin, true, cache.Generation);

        Assert.False(cache.TryGet(_id, Guid.NewGuid(), out _));
        cache.Forget([_id]);
        Assert.False(cache.TryGet(_id, _admin, out _));
    }
}
