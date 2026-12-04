using System.Data.Common;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Data;

/// <summary>
/// The AdminKit connection pool on the runtime connection string. It is not registered as
/// <see cref="NpgsqlDataSource"/>, because the host often registers its own.
/// </summary>
internal sealed class AdminKitDataSource : IAsyncDisposable, IDisposable
{
    private readonly Lazy<DbDataSource> _dataSource;

    public AdminKitDataSource(IOptions<AdminKitOptions> options)
        : this(() => NpgsqlDataSource.Create(options.Value.ConnectionString!))
    {
    }

    /// <summary>For tests: a data source from <paramref name="create"/>.</summary>
    internal AdminKitDataSource(Func<DbDataSource> create)
    {
        _dataSource = new Lazy<DbDataSource>(create, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public DbDataSource DataSource => _dataSource.Value;

    public void Dispose()
    {
        if (_dataSource.IsValueCreated)
        {
            _dataSource.Value.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource.IsValueCreated)
        {
            await _dataSource.Value.DisposeAsync().ConfigureAwait(false);
        }
    }
}
