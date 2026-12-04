using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace AdminKit.Tests.Data;

/// <summary>A data source that records opened connections and transaction outcomes. No database.</summary>
internal sealed class FakeDataSource : DbDataSource
{
    public List<FakeConnection> Connections { get; } = [];

    [AllowNull]
    public override string ConnectionString => "fake";

    protected override DbConnection CreateDbConnection()
    {
        var connection = new FakeConnection();
        Connections.Add(connection);
        return connection;
    }
}

internal sealed class FakeConnection : DbConnection
{
    private ConnectionState _state = ConnectionState.Closed;

    public List<FakeTransaction> Transactions { get; } = [];

    public bool IsDisposed { get; private set; }

    [AllowNull]
    public override string ConnectionString { get; set; } = "fake";

    public override string Database => "fake";

    public override string DataSource => "fake";

    public override string ServerVersion => "0";

    public override ConnectionState State => _state;

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

    public override void Close() => _state = ConnectionState.Closed;

    public override void Open() => _state = ConnectionState.Open;

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        var transaction = new FakeTransaction(this);
        Transactions.Add(transaction);
        return transaction;
    }

    protected override DbCommand CreateDbCommand() => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        _state = ConnectionState.Closed;
        base.Dispose(disposing);
    }
}

internal sealed class FakeTransaction(FakeConnection connection) : DbTransaction
{
    public bool Committed { get; private set; }

    public bool RolledBack { get; private set; }

    public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

    protected override DbConnection DbConnection => connection;

    public override void Commit() => Committed = true;

    public override void Rollback() => RolledBack = true;
}
