using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace AdminKit.Data;

/// <summary>Builds the options of <see cref="AdminKitDbContext"/> the same way at run time and at design time.</summary>
internal static class AdminKitDbContextOptions
{
    /// <summary>The Npgsql settings of every AdminKit context: the history table in schema <c>admin</c>.</summary>
    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        ArgumentNullException.ThrowIfNull(npgsql);
        npgsql.MigrationsHistoryTable(AdminKitDbContext.MigrationsHistoryTable, AdminKitDbContext.Schema);
    }

    /// <summary>Creates options. <paramref name="useNpgsql"/> calls one of the <c>UseNpgsql</c> overloads with <see cref="ConfigureNpgsql"/>.</summary>
    public static DbContextOptions<AdminKitDbContext> Create(
        Action<DbContextOptionsBuilder<AdminKitDbContext>> useNpgsql,
        ILoggerFactory? loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(useNpgsql);
        var builder = new DbContextOptionsBuilder<AdminKitDbContext>();
        useNpgsql(builder);
        if (loggerFactory is not null)
        {
            builder.UseLoggerFactory(loggerFactory);
        }

        return builder.Options;
    }
}
