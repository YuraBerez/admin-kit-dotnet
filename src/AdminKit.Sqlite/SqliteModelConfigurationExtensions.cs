using AdminKit.Data;

namespace Microsoft.EntityFrameworkCore;

/// <summary>
/// The date mapping of the host's own SQLite context. AdminKit maps its own tables itself; call this
/// for the host tables that AdminKit reads (for example the Identity user table).
/// </summary>
public static class SqliteModelConfigurationExtensions
{
    /// <summary>
    /// Stores every <see cref="DateTimeOffset"/> and <c>DateTimeOffset?</c> property of the context as an
    /// INTEGER of UTC microseconds since the Unix epoch, as AdminKit does for its own tables. SQLite
    /// stores a <see cref="DateTimeOffset"/> as text by default and cannot compare or sort it. Call it
    /// in <c>ConfigureConventions</c> of a context that uses SQLite (for example under
    /// <c>if (Database.IsSqlite())</c>); a context on another provider does not call it. It changes
    /// the column type of a table that already has rows: see the upgrade note in the Identity guide.
    /// </summary>
    /// <param name="builder">The convention configuration of the context.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static ModelConfigurationBuilder UseAdminKitSqliteDateTimes(this ModelConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Properties<DateTimeOffset>().HaveConversion<SqliteTimeConverter>();
        builder.DefaultTypeMapping<DateTimeOffset>().HasConversion<SqliteTimeConverter>();
        return builder;
    }
}
