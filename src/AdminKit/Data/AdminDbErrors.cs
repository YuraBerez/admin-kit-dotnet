using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;

namespace AdminKit.Data;

/// <summary>The kind of a database error that AdminKit handles.</summary>
internal enum AdminDbError
{
    /// <summary>Another error, or no database error.</summary>
    None,

    /// <summary>A unique index or primary key refused the row.</summary>
    Unique,

    /// <summary>An insert or update refers to a row that does not exist.</summary>
    ForeignKey,

    /// <summary>A delete refers to a row that other rows still use.</summary>
    InUse,

    /// <summary>The audit guard or a missing right refused the statement.</summary>
    Guard,
}

/// <summary>
/// Classifies the errors of the three supported providers without a driver reference (ADR-0012), so
/// that it also works for a host entity context on another provider than the AdminKit database.
/// PostgreSQL: <see cref="DbException.SqlState"/>. SQL Server: <c>SqlException.Number</c>. SQLite:
/// <c>SqliteException.SqliteExtendedErrorCode</c>. The two properties are read by name.
/// </summary>
internal static class AdminDbErrors
{
    private const string SqlServerException = "Microsoft.Data.SqlClient.SqlException";
    private const string SqliteException = "Microsoft.Data.Sqlite.SqliteException";

    private static readonly ConcurrentDictionary<(Type Type, string Name), PropertyInfo?> Properties = new();

    /// <summary>The kind of the first database error in <paramref name="exception"/> and its inner exceptions.</summary>
    /// <param name="exception">The exception, often a <c>DbUpdateException</c>.</param>
    /// <param name="delete">The statement was a delete: a foreign key error means "in use".</param>
    public static AdminDbError Classify(Exception? exception, bool delete = false)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException db)
            {
                return Classify(db, delete);
            }
        }

        return AdminDbError.None;
    }

    private static AdminDbError Classify(DbException exception, bool delete)
    {
        switch (exception.GetType().FullName)
        {
            case SqlServerException:
                return Read(exception, "Number") switch
                {
                    2627 or 2601 => AdminDbError.Unique,
                    547 when exception.Message.Contains("REFERENCE", StringComparison.Ordinal)
                        || exception.Message.Contains("FOREIGN KEY", StringComparison.Ordinal) => delete ? AdminDbError.InUse : AdminDbError.ForeignKey,
                    50001 or 229 or 230 => AdminDbError.Guard,
                    _ => AdminDbError.None,
                };
            case SqliteException:
                return Read(exception, "SqliteExtendedErrorCode") switch
                {
                    2067 or 1555 => AdminDbError.Unique,
                    787 => delete ? AdminDbError.InUse : AdminDbError.ForeignKey,

                    // SQLite runs an ON DELETE RESTRICT action as a trigger: same code, its own message.
                    1811 when exception.Message.Contains("FOREIGN KEY", StringComparison.Ordinal) => AdminDbError.InUse,
                    1811 => AdminDbError.Guard,
                    _ => AdminDbError.None,
                };
            default:
                return exception.SqlState switch
                {
                    "23505" => AdminDbError.Unique,
                    "23503" => delete ? AdminDbError.InUse : AdminDbError.ForeignKey,
                    "23001" => AdminDbError.InUse,
                    "42501" => AdminDbError.Guard,
                    _ => AdminDbError.None,
                };
        }
    }

    /// <summary>
    /// True when <paramref name="exception"/> or an inner exception says that a table does not exist:
    /// PostgreSQL 42P01, SQL Server 208, SQLite "no such table". A host can start before the migration.
    /// </summary>
    public static bool IsMissingTable(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException db)
            {
                return db.GetType().FullName switch
                {
                    SqlServerException => Read(db, "Number") == 208,
                    SqliteException => db.Message.Contains("no such table", StringComparison.Ordinal),
                    _ => db.SqlState == "42P01",
                };
            }
        }

        return false;
    }

    private static int? Read(DbException exception, string name)
    {
        var property = Properties.GetOrAdd((exception.GetType(), name), key => key.Type.GetProperty(key.Name, BindingFlags.Public | BindingFlags.Instance));
        return property?.GetValue(exception) as int?;
    }
}
