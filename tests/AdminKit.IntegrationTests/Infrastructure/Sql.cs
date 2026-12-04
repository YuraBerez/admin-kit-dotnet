using System.Reflection;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>Runs one constant SQL statement for a check.</summary>
internal static class Sql
{
    /// <summary>The number of AdminKit migrations: the rows of a full history table.</summary>
    public static long MigrationCount { get; } = typeof(AdminKitDbContext).Assembly.GetTypes()
        .Count(t => t.IsSubclassOf(typeof(Migration)) && t.GetCustomAttribute<DbContextAttribute>()?.ContextType == typeof(AdminKitDbContext));

    /// <summary>Runs a statement with named parameters (<c>@p0</c>, <c>@p1</c>, ...).</summary>
    public static async Task ExecAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        for (var i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("p" + i, parameters[i]);
        }

        await command.ExecuteNonQueryAsync();
    }

    public static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>SELECT, INSERT, UPDATE and DELETE rights of a role on a table, as "t,f,f,f".</summary>
    public static async Task<string> TablePrivilegesAsync(string connectionString, string role, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT concat_ws(',', has_table_privilege(@role, @table, 'SELECT'), has_table_privilege(@role, @table, 'INSERT'), " +
            "has_table_privilege(@role, @table, 'UPDATE'), has_table_privilege(@role, @table, 'DELETE'))",
            connection);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("table", table);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    public static async Task<bool> TableExistsAsync(string connectionString, string table)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT to_regclass(@table) IS NOT NULL", connection);
        command.Parameters.AddWithValue("table", table);
        return (bool)(await command.ExecuteScalarAsync())!;
    }
}
