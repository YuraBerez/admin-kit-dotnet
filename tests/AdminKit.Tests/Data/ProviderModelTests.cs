using System.Net;
using System.Text.RegularExpressions;
using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AdminKit.Tests.Data;

/// <summary>The three dialects without a database (ADR-0012): models, migrations, names and options.</summary>
public sealed partial class ProviderModelTests
{
    public static TheoryData<string> Providers => new() { "postgresql", "sqlserver", "sqlite" };

    [GeneratedRegex(@"'10\.0\.\d+'\);")]
    private static partial Regex ProductVersion();

    [Theory]
    [MemberData(nameof(Providers))]
    public void Model_has_no_changes_without_a_migration(string provider)
    {
        using var context = Context(provider);

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Migrations_are_internal_and_in_the_provider_assembly(string provider)
    {
        using var context = Context(provider);
        var assembly = context.Dialect.GetType().Assembly;
        var types = assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Migration)) || t.IsSubclassOf(typeof(ModelSnapshot))).ToList();

        Assert.NotEmpty(types);
        Assert.All(types, t => Assert.False(t.IsPublic, $"{t.Name} is public"));
        Assert.DoesNotContain(typeof(AdminKitDbContext).Assembly.GetTypes(), t => t.IsSubclassOf(typeof(Migration)));
    }

    [Fact]
    public void PostgreSql_migrations_give_the_script_of_0_4_0()
    {
        using var context = Context("postgresql");
        // The migrations of 0.4.0 never change (forward-only). The script stops at the Audit migration, so later migrations are not in it.
        var script = context.GetService<IMigrator>().GenerateScript(toMigration: "20261204130916_Audit");
        using var stream = typeof(ProviderModelTests).Assembly.GetManifestResourceStream("PostgreSqlMigrations-0.4.0.sql")!;
        var golden = new StreamReader(stream).ReadToEnd();

        Assert.Equal(Normalize(golden), Normalize(ProductVersion().Replace(script, "'<efversion>');")));
    }

    [Fact]
    public void Core_has_no_database_driver()
    {
        var references = typeof(AdminKitDbContext).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();

        Assert.DoesNotContain(references, n => n!.StartsWith("Npgsql", StringComparison.Ordinal)
            || n.StartsWith("Microsoft.Data.SqlClient", StringComparison.Ordinal)
            || n.StartsWith("Microsoft.Data.Sqlite", StringComparison.Ordinal)
            || n.StartsWith("Microsoft.EntityFrameworkCore.SqlServer", StringComparison.Ordinal)
            || n.StartsWith("Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("postgresql", "admin", "audit_entries", "__migrations_history")]
    [InlineData("sqlserver", "admin", "audit_entries", "__migrations_history")]
    [InlineData("sqlite", null, "admin_audit_entries", "admin_migrations_history")]
    public void Tables_and_history_table_have_the_names_of_the_provider(string provider, string? schema, string audit, string history)
    {
        using var context = Context(provider);
        var entity = context.Model.FindEntityType(typeof(AdminAuditEntryRow))!;

        Assert.Equal(schema, entity.GetSchema());
        Assert.Equal(audit, entity.GetTableName());
        Assert.Contains(history, context.GetService<IHistoryRepository>().GetCreateIfNotExistsScript(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("postgresql", "inet")]
    [InlineData("sqlserver", "varbinary(16)")]
    [InlineData("sqlite", "BLOB")]
    public void Audit_ip_column_has_the_type_of_the_provider(string provider, string type)
    {
        using var context = Context(provider);

        Assert.Equal(type, context.Model.FindEntityType(typeof(AdminAuditEntryRow))!.FindProperty(nameof(AdminAuditEntryRow.Ip))!.GetColumnType());
    }

    [Theory]
    [InlineData("203.0.113.7/32", "00000000000000000000ffffcb007107", "00000000000000000000ffffcb007107")]
    [InlineData("203.0.113.0/24", "00000000000000000000ffffcb007100", "00000000000000000000ffffcb0071ff")]
    [InlineData("0.0.0.0/0", "00000000000000000000ffff00000000", "00000000000000000000ffffffffffff")]
    [InlineData("2001:db8::/32", "20010db8000000000000000000000000", "20010db8ffffffffffffffffffffffff")]
    public void Ip_range_covers_the_network_in_16_bytes(string network, string low, string high)
    {
        var (first, last) = AdminIpBytes.Range(IPNetwork.Parse(network));

        Assert.Equal(low, Convert.ToHexStringLower(first));
        Assert.Equal(high, Convert.ToHexStringLower(last));
    }

    [Fact]
    public void Ip_bytes_store_ipv4_in_the_mapped_form_and_read_it_back_as_ipv4()
    {
        var bytes = AdminIpBytes.ToBytes(IPAddress.Parse("203.0.113.7"));

        Assert.Equal(16, bytes.Length);
        Assert.Equal(IPAddress.Parse("203.0.113.7"), AdminIpBytes.FromBytes(bytes));
        Assert.Equal(IPAddress.Parse("2001:db8::1"), AdminIpBytes.FromBytes(AdminIpBytes.ToBytes(IPAddress.Parse("2001:db8::1"))));
    }

    [Theory]
    [InlineData("a[b]", "%a\\[b]%")]
    [InlineData("50%_off\\", "%50\\%\\_off\\\\%")]
    public void Like_pattern_escapes_every_like_character(string text, string pattern) =>
        Assert.Equal(pattern, AdminEntityExpressions.LikePattern(text));

    [Fact]
    public void Like_method_is_ilike_on_postgresql_and_like_elsewhere()
    {
        using var postgres = Context("postgresql");
        using var sqlServer = Context("sqlserver");

        Assert.Equal("ILike", AdminEntityExpressions.LikeMethod(postgres).Name);
        Assert.Equal("Like", AdminEntityExpressions.LikeMethod(sqlServer).Name);
    }

    [Fact]
    public void A_second_provider_is_refused_and_the_same_provider_is_allowed_again()
    {
        var options = new AdminKitOptions().UsePostgreSql("Host=a").UsePostgreSql("Host=b");

        var error = Assert.Throws<InvalidOperationException>(() => options.UseSqlServer("Server=a"));

        Assert.Equal("Host=b", options.ConnectionString);
        Assert.Contains("UsePostgreSql", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("postgresql", "Host=localhost;Username=mig", "mig")]
    [InlineData("sqlserver", "Server=localhost;User ID=mig;Password=x", "mig")]
    [InlineData("sqlserver", "Server=localhost;Integrated Security=true", null)]
    [InlineData("sqlite", "Data Source=a.db", null)]
    public void User_name_comes_from_the_connection_string(string provider, string connectionString, string? user)
    {
        using var context = Context(provider);

        Assert.True(context.Dialect.IsConnectionString(connectionString));
        Assert.Equal(user, context.Dialect.UserName(connectionString));
        Assert.False(context.Dialect.IsConnectionString("nonsense"));
    }

    [Theory]
    [InlineData("runtime", null)]
    [InlineData("dbo", "built-in")]
    [InlineData("Public", "built-in")]
    [InlineData("public", "built-in")]
    [InlineData("guest", "built-in")]
    [InlineData("sys", "built-in")]
    [InlineData("INFORMATION_SCHEMA", "built-in")]
    [InlineData("db_owner", "fixed database roles")]
    [InlineData("db_datawriter", "fixed database roles")]
    [InlineData(" ", "empty")]
    public void Sql_server_runtime_user_names(string role, string? error)
    {
        var result = SqlServerDialect.Instance.ValidateRuntimeRole(role);

        if (error is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Contains(error, result, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(128, null)]
    [InlineData(129, "longer than 128")]
    public void Sql_server_user_name_is_at_most_128_characters(int length, string? error)
    {
        var name = new string('u', length);

        var result = SqlServerDialect.Instance.ValidateRuntimeRole(name);
        var options = new AdminKit.Hosting.AdminKitOptionsValidator().Validate(null, new AdminKitOptions
        {
            TotpIssuer = "x",
            MigrationsConnectionString = "Server=localhost;User ID=mig;Password=x",
            MigrationsGrantTo = name,
        }.UseSqlServer("Server=localhost;User ID=run;Password=x"));

        if (error is null)
        {
            Assert.Null(result);
            Assert.DoesNotContain(options.Failures ?? [], f => f.Contains("longer", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(error, result, StringComparison.Ordinal);
            Assert.Contains(options.Failures!, f => f.Contains(error, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sql_server_check_refuses_an_over_length_name_before_any_sql() =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            SqlServerDialect.Instance.CheckRuntimeRoleAsync("Server=203.0.113.1;Connect Timeout=1", new string('u', 129), CancellationToken.None));

    [Fact]
    public void Postgres_role_name_over_63_bytes_is_refused_in_the_options()
    {
        var result = new AdminKit.Hosting.AdminKitOptionsValidator().Validate(null, new AdminKitOptions
        {
            TotpIssuer = "x",
            MigrationsConnectionString = "Host=localhost;Username=mig",
            MigrationsGrantTo = new string('r', 64),
        }.UsePostgreSql("Host=localhost;Username=run"));

        Assert.Contains(result.Failures!, f => f.Contains("63 bytes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SQLite", "migrate --grant-to")]
    public void Sqlite_has_no_roles(string name, string _)
    {
        Assert.Equal(name, SqliteDialect.Instance.Name);
        Assert.False(SqliteDialect.Instance.HasRoles);
        Assert.Contains("Foreign Keys=True", SqliteDialect.WithForeignKeys("Data Source=a.db"), StringComparison.Ordinal);
    }

    private static string Normalize(string sql) => sql.Replace("\r\n", "\n", StringComparison.Ordinal).Trim('﻿', '\n', ' ');

    internal static AdminKitDbContext Context(string provider) => new(provider switch
    {
        "postgresql" => AdminKitDbContextOptions.Create(PostgreSqlDialect.Instance, "Host=localhost;Database=model_test", loggerFactory: null),
        "sqlserver" => AdminKitDbContextOptions.Create(SqlServerDialect.Instance, "Server=localhost;Database=model_test;TrustServerCertificate=true", loggerFactory: null),
        _ => AdminKitDbContextOptions.Create(SqliteDialect.Instance, "Data Source=model_test.db", loggerFactory: null),
    });
}
