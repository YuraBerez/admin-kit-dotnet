namespace AdminKit;

/// <summary>Options of AdminKit. Set them in <c>services.AddAdminKit(o =&gt; ...)</c>.</summary>
public sealed class AdminKitOptions
{
    /// <summary>The runtime connection string, set by <see cref="UseNpgsql"/>.</summary>
    internal string? ConnectionString { get; private set; }

    /// <summary>
    /// The connection string for migrations, for a separate migration role that owns schema
    /// <c>admin</c>. When it is null, migrations use the runtime connection string.
    /// </summary>
    public string? MigrationsConnectionString { get; set; }

    /// <summary>
    /// Applies the AdminKit migrations when the host starts, before it accepts requests. A failed
    /// migration stops the start. The default is false: run <c>admin-kit migrate</c> instead.
    /// </summary>
    public bool ApplyMigrationsOnStart { get; set; }

    /// <summary>
    /// The runtime role that gets the data rights on schema <c>admin</c> after a migration on
    /// start. Use it only with <see cref="MigrationsConnectionString"/>. The command line uses
    /// <c>admin-kit migrate --grant-to &lt;role&gt;</c> instead.
    /// </summary>
    public string? MigrationsGrantTo { get; set; }

    /// <summary>Sets the PostgreSQL connection string that AdminKit uses at run time. Required.</summary>
    /// <param name="connectionString">An Npgsql connection string to the host's database.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is null, empty or white space.</exception>
    public AdminKitOptions UseNpgsql(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConnectionString = connectionString;
        return this;
    }
}
