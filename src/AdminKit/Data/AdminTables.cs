using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace AdminKit.Data;

/// <summary>
/// The quoted table names of the AdminKit model for the few raw SQL statements, so that the SQL uses
/// the schema and the prefix of the provider (<c>admin.x</c>, or <c>admin_x</c> on SQLite).
/// </summary>
internal static class AdminTables
{
    /// <summary>The quoted, schema-qualified table name of <typeparamref name="T"/> in the model of <paramref name="context"/>.</summary>
    public static string Name<T>(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entity = context.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not in the model of {context.GetType().Name}.");
        return context.GetService<ISqlGenerationHelper>().DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
    }

    /// <summary>The quoted column name of the property <paramref name="property"/> of <typeparamref name="T"/>.</summary>
    public static string Column<T>(DbContext context, string property)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entity = context.Model.FindEntityType(typeof(T))!;
        var column = entity.FindProperty(property)?.GetColumnName()
            ?? throw new InvalidOperationException($"{typeof(T).Name} has no property {property}.");
        return context.GetService<ISqlGenerationHelper>().DelimitIdentifier(column);
    }

    /// <summary>
    /// <c>SELECT * FROM t WHERE c1 = {0} AND c2 = {1}</c> from the model names of the context: the
    /// text for <c>FromSqlRaw</c> with <see cref="Values"/> as the parameters. <paramref name="tableHint"/>
    /// goes after the table name (SQL Server lock hints), <paramref name="suffix"/> after the condition.
    /// </summary>
    public static string Select<T>(DbContext context, (string Column, object Value)[] filters, string tableHint = "", string suffix = "")
    {
        ArgumentNullException.ThrowIfNull(filters);
        var conditions = filters.Select((f, i) => $"{Column<T>(context, f.Column)} = {{{i}}}");
        return $"SELECT * FROM {Name<T>(context)}{tableHint} WHERE {string.Join(" AND ", conditions)}{suffix}";
    }

    /// <summary>The parameter values of <see cref="Select"/>.</summary>
    public static object[] Values((string Column, object Value)[] filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return [.. filters.Select(f => f.Value)];
    }
}
