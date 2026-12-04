using AdminKit.Data;

namespace AdminKit.Tests.Data;

public sealed class AdminUnitOfWorkTests : IDisposable
{
    private readonly FakeDataSource _dataSource = new();
    private readonly AdminUnitOfWork _unitOfWork;

    public AdminUnitOfWorkTests()
    {
        _unitOfWork = new AdminUnitOfWork(new AdminKitDataSource(() => _dataSource));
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

    public void Dispose() => _dataSource.Dispose();
}
