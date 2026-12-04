using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace AdminKit.Data;

/// <summary>
/// Gives tables, columns, keys, foreign keys and indexes <c>snake_case</c> names. A name set
/// explicitly in the model is kept.
/// </summary>
internal sealed class SnakeCaseNamingConvention : IModelFinalizingConvention
{
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes())
        {
            if (entityType.GetTableName() is { } table)
            {
                entityType.Builder.ToTable(ToSnakeCase(table));
            }

            foreach (var property in entityType.GetDeclaredProperties())
            {
                property.Builder.HasColumnName(ToSnakeCase(property.GetColumnName()));
            }

            foreach (var key in entityType.GetDeclaredKeys())
            {
                if (key.GetName() is { } name)
                {
                    key.Builder.HasName(ToSnakeCase(name));
                }
            }

            foreach (var foreignKey in entityType.GetDeclaredForeignKeys())
            {
                if (foreignKey.GetConstraintName() is { } name)
                {
                    foreignKey.Builder.HasConstraintName(ToSnakeCase(name));
                }
            }

            foreach (var index in entityType.GetDeclaredIndexes())
            {
                if (index.GetDatabaseName() is { } name)
                {
                    index.Builder.HasDatabaseName(ToSnakeCase(name));
                }
            }
        }
    }

    /// <summary>
    /// <c>UpdatedAt</c> to <c>updated_at</c>, <c>IPAddress</c> to <c>ip_address</c>,
    /// <c>PK_Settings</c> to <c>pk_settings</c>.
    /// </summary>
    internal static string ToSnakeCase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var previous = i > 0 ? name[i - 1] : '_';
                var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                if (previous != '_' && (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && nextIsLower)))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
