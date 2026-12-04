using AdminKit.Data;
using AdminKit.Tests.Authorization;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Data;

public sealed class AdminUnitOfWorkTests : IDisposable
{
    private readonly FakeDataSource _dataSource = new();
    private readonly AdminUnitOfWork _unitOfWork;

    private ListLogger<AdminUnitOfWork> Log { get; } = new();

    public AdminUnitOfWorkTests()
    {
        _unitOfWork = new AdminUnitOfWork(new AdminKitDataSource(() => _dataSource), Log);
    }

    [Fact]
    public async Task Commits_and_returns_the_result()
    {
        var result = await _unitOfWork.ExecuteAsync(_ => Task.FromResult(42));

        Assert.Equal(42, result);
        var connection = Assert.Single(_dataSource.Connections);
        var transaction = Assert.Single(connection.Transactions);
        Assert.True(transaction.Committed);
        Assert.False(transaction.RolledBack);
        Assert.True(connection.IsDisposed);
        Assert.Null(_unitOfWork.Current);
    }

    [Fact]
    public async Task Rolls_back_and_rethrows_on_an_exception()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _unitOfWork.ExecuteAsync<int>(_ => throw new InvalidOperationException("boom")));

        Assert.Equal("boom", ex.Message);
        var transaction = Assert.Single(Assert.Single(_dataSource.Connections).Transactions);
        Assert.False(transaction.Committed);
        Assert.True(transaction.RolledBack);
        Assert.Null(_unitOfWork.Current);
    }

    [Fact]
    public async Task Nested_call_joins_the_outer_unit()
    {
        AdminUnitOfWork.ActiveUnit? outer = null;
        AdminUnitOfWork.ActiveUnit? inner = null;

        await _unitOfWork.ExecuteAsync(async ct =>
        {
            outer = _unitOfWork.Current;
            return await _unitOfWork.ExecuteAsync(_ =>
            {
                inner = _unitOfWork.Current;
                return Task.FromResult(true);
            }, ct);
        });

        Assert.NotNull(outer);
        Assert.Same(outer, inner);
        Assert.Single(Assert.Single(_dataSource.Connections).Transactions);
    }

    [Fact]
    public async Task Exception_in_a_nested_call_rolls_back_the_outer_unit()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _unitOfWork.ExecuteAsync(ct =>
            _unitOfWork.ExecuteAsync<int>(_ => throw new InvalidOperationException("inner"), ct)));

        Assert.True(Assert.Single(Assert.Single(_dataSource.Connections).Transactions).RolledBack);
    }

    [Fact]
    public async Task Units_in_parallel_flows_do_not_share_a_connection()
    {
        var gate = new TaskCompletionSource();
        var first = _unitOfWork.ExecuteAsync(async _ => { await gate.Task; return _unitOfWork.Current; });
        var second = _unitOfWork.ExecuteAsync(_ => Task.FromResult(_unitOfWork.Current));
        var secondUnit = await second;
        gate.SetResult();
        var firstUnit = await first;

        Assert.NotSame(firstUnit!.Connection, secondUnit!.Connection);
        Assert.Equal(2, _dataSource.Connections.Count);
    }

    [Fact]
    public async Task Failed_rollback_does_not_hide_the_exception_of_the_work()
    {
        _dataSource.OnTransaction = t => t.RollbackFails = true;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _unitOfWork.ExecuteAsync<int>(_ => throw new InvalidOperationException("work failed")));

        Assert.Equal("work failed", ex.Message);
        Assert.True(Assert.Single(Assert.Single(_dataSource.Connections).Transactions).RolledBack);
    }

    [Fact]
    public async Task Failed_commit_is_not_followed_by_a_rollback()
    {
        _dataSource.OnTransaction = t => t.CommitFails = true;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _unitOfWork.ExecuteAsync(_ => Task.FromResult(1)));

        Assert.Equal("commit failed", ex.Message);
        Assert.False(Assert.Single(Assert.Single(_dataSource.Connections).Transactions).RolledBack);
        Assert.Null(_unitOfWork.Current);
    }

    [Fact]
    public async Task Work_is_required()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _unitOfWork.ExecuteAsync<int>(null!));
    }

    [Fact]
    public async Task After_commit_callbacks_run_once_in_order_after_the_commit()
    {
        var calls = new List<string>();

        await _unitOfWork.ExecuteAsync(_ =>
        {
            _unitOfWork.Current!.OnCommitted(() => calls.Add("first:" + Committed()));
            _unitOfWork.Current!.OnCommitted(() => calls.Add("second:" + Committed()));
            Assert.Empty(calls);
            return Task.FromResult(true);
        });

        Assert.Equal(["first:True", "second:True"], calls);
        await _unitOfWork.ExecuteAsync(_ => Task.FromResult(true));
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public async Task After_commit_callbacks_do_not_run_after_a_rollback()
    {
        var ran = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _unitOfWork.ExecuteAsync<bool>(_ =>
        {
            _unitOfWork.Current!.OnCommitted(() => ran = true);
            throw new InvalidOperationException("after the change");
        }));

        Assert.False(ran);
    }

    [Fact]
    public async Task A_callback_of_a_nested_unit_waits_for_the_outer_commit()
    {
        var ran = false;

        await _unitOfWork.ExecuteAsync(async ct =>
        {
            await _unitOfWork.ExecuteAsync(_ =>
            {
                _unitOfWork.Current!.OnCommitted(() => ran = true);
                return Task.FromResult(true);
            }, ct);

            // The inner unit returned first; the outer unit has not committed yet.
            Assert.False(ran);
            return true;
        });

        Assert.True(ran);
    }

    [Fact]
    public async Task A_callback_of_a_nested_unit_does_not_run_when_the_outer_unit_throws_later()
    {
        var ran = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _unitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await _unitOfWork.ExecuteAsync(_ =>
            {
                _unitOfWork.Current!.OnCommitted(() => ran = true);
                return Task.FromResult(true);
            }, ct);
            throw new InvalidOperationException("outer work failed");
        }));

        Assert.False(ran);
    }

    [Fact]
    public async Task A_failed_callback_is_logged_and_the_commit_and_the_next_callbacks_stay()
    {
        var next = false;

        var result = await _unitOfWork.ExecuteAsync(_ =>
        {
            _unitOfWork.Current!.OnCommitted(() => throw new InvalidOperationException("callback failed"));
            _unitOfWork.Current!.OnCommitted(() => next = true);
            return Task.FromResult(7);
        });

        Assert.Equal(7, result);
        Assert.True(Assert.Single(Assert.Single(_dataSource.Connections).Transactions).Committed);
        Assert.True(next);
        var entry = Assert.Single(Log.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    [Fact]
    public async Task Unit_items_live_as_long_as_the_unit()
    {
        var key = new object();

        await _unitOfWork.ExecuteAsync(_ =>
        {
            var first = _unitOfWork.Current!.GetOrAddItem(key, () => new object());
            Assert.Same(first, _unitOfWork.Current!.GetOrAddItem(key, () => new object()));
            Assert.True(_unitOfWork.Current!.TryGetItem(key, out var found));
            Assert.Same(first, found);
            return Task.FromResult(true);
        });

        await _unitOfWork.ExecuteAsync(ct =>
        {
            Assert.False(_unitOfWork.Current!.TryGetItem(key, out _));
            return Task.FromResult(true);
        });
    }

    public void Dispose() => _dataSource.Dispose();

    private bool Committed() => _dataSource.Connections[^1].Transactions[^1].Committed;
}
