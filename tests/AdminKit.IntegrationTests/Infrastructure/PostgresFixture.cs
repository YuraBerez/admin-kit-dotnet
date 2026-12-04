using Npgsql;
using Testcontainers.PostgreSql;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// One PostgreSQL container per test class. Each test makes its own database and roles with
/// generated names, so tests do not share state.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string RolePassword = "test-only";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Creates an empty database and returns its superuser connection string.</summary>
    public async Task<string> CreateDatabaseAsync(string? owner = null)
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await ExecScriptAsync(owner is null ? $"CREATE DATABASE {name};" : $"CREATE DATABASE {name} OWNER \"{owner}\";");
        return ConnectionString(name);
    }

    /// <summary>Creates a login role. The name is quoted, so it can have spaces and capitals.</summary>
    public async Task<string> CreateRoleAsync(string prefix = "role", bool superuser = false, bool createRole = false)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        var attributes = (superuser ? "SUPERUSER " : string.Empty) + (createRole ? "CREATEROLE " : string.Empty);
        await ExecScriptAsync($"CREATE ROLE \"{name}\" LOGIN {attributes}PASSWORD '{RolePassword}';");
        return name;
    }

    /// <summary>Makes <paramref name="member"/> a member of <paramref name="role"/>; <paramref name="inherit"/> false gives SET only.</summary>
    public Task GrantMembershipAsync(string role, string member, bool inherit = true) =>
        ExecScriptAsync($"GRANT \"{role}\" TO \"{member}\" WITH INHERIT {(inherit ? "TRUE" : "FALSE")};");

    /// <summary>The connection string of a database, as the superuser or as a role.</summary>
    public string ConnectionString(string database, string? role = null)
    {
        var builder = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database };
        if (role is not null)
        {
            builder.Username = role;
            builder.Password = RolePassword;
        }

        return builder.ConnectionString;
    }

    /// <summary>The same database as <paramref name="connectionString"/>, as <paramref name="role"/>.</summary>
    public string As(string connectionString, string role) =>
        ConnectionString(new NpgsqlConnectionStringBuilder(connectionString).Database!, role);

    // DDL with generated names goes through psql in the container, not through an ADO.NET command.
    private async Task ExecScriptAsync(string sql)
    {
        var result = await _container.ExecScriptAsync(sql);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"psql failed: {result.Stderr}");
        }
    }
}
