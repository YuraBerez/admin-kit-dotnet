using AdminKit.Data;
using AdminKit.Security;
using Microsoft.Extensions.Options;

namespace AdminKit.Hosting;

/// <summary>Checks <see cref="AdminKitOptions"/> on start and before a command runs.</summary>
internal sealed class AdminKitOptionsValidator : IValidateOptions<AdminKitOptions>
{
    private const int MaximumRetentionDays = 3650;
    private const int MaximumProductNameLength = 100;

    /// <summary>The message when no provider package set the database.</summary>
    internal const string NoDatabase =
        "AdminKit has no database connection. Call o.UsePostgreSql, o.UseSqlServer or o.UseSqlite (packages AdminKit.PostgreSql, AdminKit.SqlServer, AdminKit.Sqlite) in services.AddAdminKit(o => ...).";

    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.Dialect is not { } dialect || options.ConnectionString is null)
        {
            failures.Add(NoDatabase);
            dialect = null;
        }
        else if (!dialect.IsConnectionString(options.ConnectionString))
        {
            failures.Add($"The connection string given to o.{dialect.OptionsMethod}(...) is not a valid {dialect.ConnectionStringName} connection string.");
        }

        if (dialect is not null && options.MigrationsConnectionString is not null && !dialect.IsConnectionString(options.MigrationsConnectionString))
        {
            failures.Add($"AdminKitOptions.MigrationsConnectionString is not a valid {dialect.ConnectionStringName} connection string.");
        }

        if (options.MigrationsGrantTo is not null && dialect is { HasRoles: false })
        {
            failures.Add($"AdminKitOptions.MigrationsGrantTo: {dialect.Name} has no database roles. Remove the setting.");
        }
        else if (options.MigrationsGrantTo is not null && dialect is not null)
        {
            if (dialect.ValidateRuntimeRole(options.MigrationsGrantTo) is { } error)
            {
                failures.Add($"AdminKitOptions.MigrationsGrantTo: {error}");
            }

            if (options.MigrationsConnectionString is null)
            {
                failures.Add("AdminKitOptions.MigrationsGrantTo needs MigrationsConnectionString. With one database role, the runtime role owns the tables and needs no grant.");
            }
            else if (dialect.IsConnectionString(options.MigrationsConnectionString)
                && string.Equals(dialect.UserName(options.MigrationsConnectionString), options.MigrationsGrantTo, StringComparison.Ordinal))
            {
                failures.Add("AdminKitOptions.MigrationsGrantTo is the user of MigrationsConnectionString. The migration role owns the tables and needs no grant; set MigrationsGrantTo to the runtime role.");
            }
        }

        ValidateBranding(options, failures);
        ValidateCache(options.Cache, failures);
        ValidateAuth(options, failures);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateCache(AdminCacheOptions cache, List<string> failures)
    {
        if (!cache.UseDistributedCache)
        {
            return;
        }

        if (string.IsNullOrEmpty(cache.KeyPrefix)
            || cache.KeyPrefix.Length > AdminCacheOptions.MaxKeyPrefixLength
            || cache.KeyPrefix.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            failures.Add($"Cache.KeyPrefix must have 1 to {AdminCacheOptions.MaxKeyPrefixLength} characters without white space when Cache.UseDistributedCache is true, for example o.Cache.KeyPrefix = \"example-admin:\". Two hosts that share one distributed cache need different prefixes.");
        }
    }

    private static void ValidateBranding(AdminKitOptions options, List<string> failures)
    {
        if (string.IsNullOrWhiteSpace(options.ProductName) || options.ProductName.Length > MaximumProductNameLength)
        {
            failures.Add($"AdminKitOptions.ProductName must have 1 to {MaximumProductNameLength} characters, for example o.ProductName = \"Example Admin\".");
        }

        if (options.LogoUrl is { } logo && !IsLogoUrl(logo))
        {
            failures.Add("AdminKitOptions.LogoUrl must be a root path of the own origin, for example \"/brand/logo.svg\", or a data:image/ URL. The admin CSP loads images only from the same origin and data:.");
        }

        if (options.PrimaryColor is not null && !Shell.AdminTheme.IsHexColor(options.PrimaryColor))
        {
            failures.Add("AdminKitOptions.PrimaryColor must be a colour in the form #RRGGBB, for example o.PrimaryColor = \"#0F766E\".");
        }
    }

    // A root path ("/x", not "//host" or "/\\host") or a data: image. The CSP (img-src 'self' data:) blocks the rest.
    internal static bool IsLogoUrl(string value) =>
        value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
        || (value.Length > 1 && value[0] == '/' && value[1] is not '/' and not '\\' && !value.Any(char.IsWhiteSpace));

    private static void ValidateAuth(AdminKitOptions options, List<string> failures)
    {
        if (!Enum.IsDefined(options.Mfa))
        {
            failures.Add("AdminKitOptions.Mfa is not a defined AdminMfaPolicy value.");
        }

        if (string.IsNullOrWhiteSpace(options.TotpIssuer))
        {
            failures.Add("AdminKitOptions.TotpIssuer is required: the name that authenticator apps show for the admin accounts, for example o.TotpIssuer = \"Example Admin\".");
        }

        var session = options.Session;
        Range(failures, "Session.IdleTimeout", session.IdleTimeout, TimeSpan.FromMinutes(5), TimeSpan.FromHours(12));
        Range(failures, "Session.AbsoluteTimeout", session.AbsoluteTimeout, session.IdleTimeout, TimeSpan.FromDays(7), "Session.IdleTimeout");
        Range(failures, "Session.SecurityStampValidationInterval", session.SecurityStampValidationInterval, TimeSpan.Zero, TimeSpan.FromMinutes(30));

        var signIn = options.SignIn;
        Range(failures, "SignIn.MaxFailedAttempts", signIn.MaxFailedAttempts, 3, 20);
        Range(failures, "SignIn.LockoutDuration", signIn.LockoutDuration, TimeSpan.FromMinutes(1), TimeSpan.FromHours(24));
        Range(failures, "SignIn.RateLimitPerMinute", signIn.RateLimitPerMinute, 3, 100);

        Range(failures, "Password.MinLength", options.Password.MinLength, 8, 64);

        Range(failures, "Invitations.Lifetime", options.Invitations.Lifetime, TimeSpan.FromHours(1), TimeSpan.FromDays(14));
        Range(failures, "Invitations.PasswordResetLifetime", options.Invitations.PasswordResetLifetime, TimeSpan.FromMinutes(15), TimeSpan.FromDays(7));

        foreach (var host in options.Hosts)
        {
            if (!AdminHostPattern.TryParse(host, out _))
            {
                failures.Add($"AdminKitOptions.RequireHost: '{host}' is not a host name. Use a name such as admin.example.com, optionally with :port, :* or a leading *.");
            }
        }

        foreach (var network in options.Networks)
        {
            if (!AdminAccessFilter.TryParseNetwork(network, out _))
            {
                failures.Add($"AdminKitOptions.AllowNetworks: '{network}' is not a network in CIDR notation, for example 10.0.0.0/8 or 2001:db8::/32 (no bits set after the prefix).");
            }
        }

        if (options.Audit.RetentionDays is int retentionDays)
        {
            Range(failures, "Audit.RetentionDays", retentionDays, AdminAuditOptions.MinimumRetentionDays, MaximumRetentionDays);
        }
    }

    private static void Range<T>(List<string> failures, string name, T value, T min, T max, string? minName = null)
        where T : IComparable<T>
    {
        if (value.CompareTo(min) < 0 || value.CompareTo(max) > 0)
        {
            failures.Add($"AdminKitOptions.{name} is {value}. It must be from {minName ?? min.ToString()} to {max}.");
        }
    }

}
