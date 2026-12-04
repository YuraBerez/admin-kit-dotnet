using AdminKit.Data;
using Microsoft.Extensions.Logging;

namespace AdminKit.Audit;

/// <summary>The start check of the runtime role rights on <c>admin.audit_entries</c>.</summary>
internal interface IAdminAuditStartCheck
{
    /// <summary>Throws when the table is missing or the runtime role cannot insert; logs a warning for weak rights.</summary>
    Task CheckAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Fails closed: a host that cannot write audit entries does not serve the admin. Sign-in writes its
/// entry in the same unit as the sign-in, so without the right no admin could sign in.
/// </summary>
internal sealed partial class AdminAuditStartCheck(AdminKitDataSource dataSource, ILogger<AdminAuditStartCheck> logger) : IAdminAuditStartCheck
{
    // A catalog lookup, not to_regclass: to_regclass fails without USAGE on schema admin (a runtime
    // role that never got a grant). An insert needs USAGE on the schema and INSERT on the table.
    // MEMBER, not USAGE, for the owner: a member without INHERIT can still SET ROLE to the owner.
    // CREATEROLE counts as owner rights (on PostgreSQL 15 and earlier it can grant itself the owner).
    private const string RightsSql = """
        SELECT c.oid IS NOT NULL,
               c.oid IS NOT NULL AND has_schema_privilege(c.relnamespace, 'USAGE') AND has_table_privilege(c.oid, 'INSERT'),
               c.oid IS NOT NULL AND has_table_privilege(c.oid, 'UPDATE'),
               c.oid IS NOT NULL AND pg_has_role(current_user, c.relowner, 'MEMBER'),
               (SELECT rolsuper OR rolcreaterole FROM pg_roles WHERE rolname = current_user)
        FROM (SELECT 1) one
        LEFT JOIN (pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'admin')
          ON c.relname = 'audit_entries' AND c.relkind IN ('r', 'p')
        """;

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = RightsSql;
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    var exists = reader.GetBoolean(0);
                    var canInsert = reader.GetBoolean(1);
                    var canUpdate = reader.GetBoolean(2);
                    var ownerRights = reader.GetBoolean(3) || reader.GetBoolean(4);
                    if (!exists)
                    {
                        throw new InvalidOperationException(
                            "AdminKit audit table is missing; run `admin-kit migrate` (or set o.ApplyMigrationsOnStart).");
                    }

                    if (!canInsert)
                    {
                        throw new InvalidOperationException(
                            "AdminKit cannot write audit entries; run `admin-kit migrate --grant-to <runtime-role>` (or set o.MigrationsGrantTo).");
                    }

                    if (ownerRights)
                    {
                        LogOwnerRights(logger);
                    }
                    else if (canUpdate)
                    {
                        LogCanUpdate(logger);
                    }
                }
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The AdminKit database role can disable the audit triggers; use a separate runtime role (see Database roles).")]
    private static partial void LogOwnerRights(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The AdminKit runtime role can update audit entries (the trigger still blocks it); run the grant again.")]
    private static partial void LogCanUpdate(ILogger logger);
}
