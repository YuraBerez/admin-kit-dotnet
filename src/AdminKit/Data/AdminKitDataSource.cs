using System.Data.Common;
using AdminKit.Hosting;
using Microsoft.Extensions.Options;

namespace AdminKit.Data;

/// <summary>
/// The AdminKit connection pool on the runtime connection string, made by the dialect. It is not
/// registered as the provider's data source type, because the host often registers its own.
/// </summary>
internal sealed class AdminKitDataSource : IAsyncDisposable, IDisposable
{
    private readonly Lazy<DbDataSource> _dataSource;

    public AdminKitDataSource(IOptions<AdminKitOptions> options)
        : this(() => DialectOf(options.Value).CreateDataSource(options.Value.ConnectionString!))
    {
    }

    internal AdminKitDataSource(Func<DbDataSource> create)
    {
        _dataSource = new Lazy<DbDataSource>(create, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public DbDataSource DataSource => _dataSource.Value;

    /// <summary>The dialect of the options.</summary>
    /// <exception cref="InvalidOperationException">No provider package set the database.</exception>
    public static AdminDbDialect DialectOf(AdminKitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Dialect ?? throw new InvalidOperationException(AdminKitOptionsValidator.NoDatabase);
    }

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
