using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Data;

/// <summary>Creates the options of <see cref="AdminKitDbContext"/> with the provider of a dialect.</summary>
internal static class AdminKitDbContextOptions
{
    /// <summary>Options on an open connection (a unit of work).</summary>
    public static DbContextOptions<AdminKitDbContext> Create(AdminDbDialect dialect, DbConnection connection, ILoggerFactory? loggerFactory) =>
        Create(dialect, b => dialect.UseProvider(b, connection), loggerFactory);

    /// <summary>Options on the runtime data source.</summary>
    public static DbContextOptions<AdminKitDbContext> Create(AdminDbDialect dialect, DbDataSource dataSource, ILoggerFactory? loggerFactory) =>
        Create(dialect, b => dialect.UseProvider(b, dataSource), loggerFactory);

    /// <summary>Options on a connection string (migrations, design time, model tests).</summary>
    public static DbContextOptions<AdminKitDbContext> Create(AdminDbDialect dialect, string connectionString, ILoggerFactory? loggerFactory) =>
        Create(dialect, b => dialect.UseProvider(b, connectionString), loggerFactory);

    /// <summary>The dialect of the options.</summary>
    /// <exception cref="InvalidOperationException">The options were not made by this class.</exception>
    public static AdminDbDialect DialectOf(DbContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.FindExtension<DialectExtension>()?.Dialect
            ?? throw new InvalidOperationException("AdminKitDbContext needs options from AdminKitDbContextOptions.Create.");
    }

    private static DbContextOptions<AdminKitDbContext> Create(
        AdminDbDialect dialect,
        Action<DbContextOptionsBuilder> useProvider,
        ILoggerFactory? loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var builder = new DbContextOptionsBuilder<AdminKitDbContext>();
        useProvider(builder);
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new DialectExtension(dialect));
        if (loggerFactory is not null)
        {
            builder.UseLoggerFactory(loggerFactory);
        }

        return builder.Options;
    }

    /// <summary>Carries the dialect in the options. It adds no service.</summary>
    private sealed class DialectExtension(AdminDbDialect dialect) : IDbContextOptionsExtension
    {
        private DbContextOptionsExtensionInfo? _info;

        public AdminDbDialect Dialect { get; } = dialect;

        public DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

        public void ApplyServices(IServiceCollection services)
        {
        }

        public void Validate(IDbContextOptions options)
        {
        }

        private sealed class ExtensionInfo(DialectExtension extension) : DbContextOptionsExtensionInfo(extension)
        {
            public override bool IsDatabaseProvider => false;

            public override string LogFragment => $"AdminKitDialect={extension.Dialect.Name} ";

            public override int GetServiceProviderHashCode() => extension.Dialect.GetType().GetHashCode();

            public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) =>
                other is ExtensionInfo info && info.Extension is DialectExtension e && e.Dialect.GetType() == extension.Dialect.GetType();

            public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) =>
                debugInfo["AdminKit:Dialect"] = extension.Dialect.Name;
        }
    }
}
