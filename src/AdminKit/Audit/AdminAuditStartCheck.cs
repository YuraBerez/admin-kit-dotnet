using AdminKit.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Audit;

/// <summary>The start check of the runtime role rights on the audit table.</summary>
internal interface IAdminAuditStartCheck
{
    /// <summary>Throws when the table is missing or the runtime role cannot insert; logs a warning for weak rights.</summary>
    Task CheckAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Fails closed: a host that cannot write audit entries does not serve the admin. Sign-in writes its
/// entry in the same unit as the sign-in, so without the right no admin could sign in. The rights
/// query is in the dialect (PostgreSQL: catalog and role membership; SQL Server: effective
/// permissions; SQLite: the table and the guard triggers).
/// </summary>
internal sealed partial class AdminAuditStartCheck(
    AdminKitDataSource dataSource,
    IOptions<AdminKitOptions> options,
    ILogger<AdminAuditStartCheck> logger) : IAdminAuditStartCheck
{
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        var dialect = AdminKitDataSource.DialectOf(options.Value);
        var connection = await dataSource.DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var rights = await dialect.ReadAuditRightsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (!rights.Exists)
            {
                throw new InvalidOperationException(
                    "AdminKit audit table is missing; run `admin-kit migrate` (or set o.ApplyMigrationsOnStart).");
            }

            if (!rights.CanInsert)
            {
                throw new InvalidOperationException(
                    "AdminKit cannot write audit entries; run `admin-kit migrate --grant-to <runtime-role>` (or set o.MigrationsGrantTo).");
            }

            if (!dialect.EnforcesAuditGuard)
            {
                LogNotEnforced(logger, dialect.Name);
            }
            else if (rights.OwnerRights)
            {
                LogOwnerRights(logger);
            }
            else if (rights.CanUpdate)
            {
                LogCanUpdate(logger);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The AdminKit database role can disable the audit triggers; use a separate runtime role (see Database roles).")]
    private static partial void LogOwnerRights(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The AdminKit runtime role can update audit entries (the trigger still blocks it); run the grant again.")]
    private static partial void LogCanUpdate(ILogger logger);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "{Database} cannot protect the AdminKit audit log from a process that can write the database file. The guard triggers stop bugs only.")]
    private static partial void LogNotEnforced(ILogger logger, string database);
}
