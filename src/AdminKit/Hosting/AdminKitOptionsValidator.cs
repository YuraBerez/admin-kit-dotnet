using AdminKit.Data;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AdminKit.Hosting;

/// <summary>Checks <see cref="AdminKitOptions"/> on start and before a command runs.</summary>
internal sealed class AdminKitOptionsValidator : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.ConnectionString is null)
        {
            failures.Add("AdminKit has no database connection. Call o.UseNpgsql(connectionString) in services.AddAdminKit(o => ...).");
        }
        else if (!IsConnectionString(options.ConnectionString))
        {
            failures.Add("The connection string given to o.UseNpgsql(...) is not a valid Npgsql connection string.");
        }

        if (options.MigrationsConnectionString is not null && !IsConnectionString(options.MigrationsConnectionString))
        {
            failures.Add("AdminKitOptions.MigrationsConnectionString is not a valid Npgsql connection string.");
        }

        if (options.MigrationsGrantTo is not null)
        {
            if (RoleName.Validate(options.MigrationsGrantTo) is { } error)
            {
                failures.Add($"AdminKitOptions.MigrationsGrantTo: {error}");
            }

            if (options.MigrationsConnectionString is null)
            {
                failures.Add("AdminKitOptions.MigrationsGrantTo needs MigrationsConnectionString. With one database role, the runtime role owns the tables and needs no grant.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsConnectionString(string value)
    {
        try
        {
            _ = new NpgsqlConnectionStringBuilder(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
