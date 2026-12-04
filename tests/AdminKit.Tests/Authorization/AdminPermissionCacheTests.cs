using AdminKit.Authorization;

namespace AdminKit.Tests.Authorization;

public sealed class AdminPermissionCacheTests
{
    private static readonly IReadOnlySet<string> Set = new HashSet<string>(["test.read"], StringComparer.Ordinal);
    private readonly EvaluatorKit _kit = new();
    private readonly Guid _admin = Guid.NewGuid();

    [Fact]
    public void A_stored_set_lives_ten_seconds()
    {
        _kit.Cache.Store(_admin, Set, _kit.Cache.Generation);

        _kit.Time.Now += AdminPermissionCache.Lifetime - TimeSpan.FromTicks(1);
        Assert.True(_kit.Cache.TryGet(_admin, out var cached));
        Assert.Same(Set, cached);
        _kit.Time.Now += TimeSpan.FromTicks(1);
        Assert.False(_kit.Cache.TryGet(_admin, out _));
        Assert.Equal(TimeSpan.FromSeconds(10), AdminPermissionCache.Lifetime);
    }

    [Fact]
    public void Invalidate_clears_and_moves_the_generation()
    {
        var generation = _kit.Cache.Generation;
        _kit.Cache.Store(_admin, Set, generation);

        _kit.Cache.Invalidate();

        Assert.False(_kit.Cache.TryGet(_admin, out _));
        Assert.Equal(generation + 1, _kit.Cache.Generation);
    }

    [Fact]
    public void A_set_read_in_an_older_generation_is_not_stored()
    {
        var generation = _kit.Cache.Generation;
        _kit.Cache.Invalidate();

        _kit.Cache.Store(_admin, Set, generation);

        Assert.False(_kit.Cache.TryGet(_admin, out _));
    }

    [Fact]
    public async Task Invalidate_after_commit_waits_for_the_commit()
    {
        _kit.Cache.Store(_admin, Set, _kit.Cache.Generation);
        var generation = _kit.Cache.Generation;

        await _kit.UnitOfWork.ExecuteAsync(ct =>
        {
            _kit.Cache.InvalidateAfterCommit(_kit.UnitOfWork);
            Assert.True(_kit.Cache.TryGet(_admin, out _));
            Assert.Equal(generation, _kit.Cache.Generation);
            return Task.FromResult(true);
        });

        Assert.False(_kit.Cache.TryGet(_admin, out _));
        Assert.Equal(generation + 1, _kit.Cache.Generation);
    }

    [Fact]
    public async Task Invalidate_after_commit_does_nothing_on_a_rollback()
    {
        _kit.Cache.Store(_admin, Set, _kit.Cache.Generation);
        var generation = _kit.Cache.Generation;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _kit.UnitOfWork.ExecuteAsync<bool>(ct =>
        {
            _kit.Cache.InvalidateAfterCommit(_kit.UnitOfWork);
            throw new InvalidOperationException("the role change failed");
        }));

        Assert.True(_kit.Cache.TryGet(_admin, out _));
        Assert.Equal(generation, _kit.Cache.Generation);
    }

    [Fact]
    public void Invalidate_after_commit_without_a_unit_clears_now()
    {
        _kit.Cache.Store(_admin, Set, _kit.Cache.Generation);

        _kit.Cache.InvalidateAfterCommit(_kit.UnitOfWork);

        Assert.False(_kit.Cache.TryGet(_admin, out _));
    }
}
