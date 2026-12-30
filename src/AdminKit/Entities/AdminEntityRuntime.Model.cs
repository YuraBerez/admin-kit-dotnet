using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>
/// The facts of the EF model of one entity that a write channel outside the form needs, read once without a database
/// query (<see cref="AdminEntity.WriteModel"/>).
/// </summary>
/// <param name="Fields">The facts of each field, by field key.</param>
/// <param name="QueryFilters">The query filters of the root type of the entity (the named ones too).</param>
/// <param name="Scope">The expression of the base scope (<c>e.Query</c>) over the set of the context, or null without a base scope.</param>
/// <param name="ScopeFailed">True when the base scope threw at start: its reads are not known.</param>
/// <param name="Navigations">For each navigation of the entity (and its root type): the names of the properties of the entity that it reads (its foreign key, or the principal key of the entity).</param>
/// <param name="DeleteDependents">
/// The dependents that a hard delete can change or delete, as text for a start message (owned types skipped). Empty for a
/// soft delete. A foreign key counts when its delete behavior is Cascade, ClientCascade or SetNull, or when it is optional
/// and its delete behavior is not ClientNoAction: for an optional foreign key, EF sets the foreign key of a tracked dependent
/// to null on the delete with ClientSetNull (the default), Restrict and NoAction too (an Include in the base scope or an
/// AutoInclude navigation tracks the dependents). Only a required foreign key without a cascade, or an optional one with
/// ClientNoAction, leaves the dependents as they are: the database refuses the delete (in use).
/// </param>
/// <param name="TokenTypes">The CLR types of the concurrency tokens, in model order.</param>
internal sealed record AdminEntityWriteModel(
    IReadOnlyDictionary<string, AdminEntityFieldModel> Fields,
    IReadOnlyList<LambdaExpression> QueryFilters,
    Expression? Scope,
    bool ScopeFailed,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Navigations,
    IReadOnlyList<string> DeleteDependents,
    IReadOnlyList<Type> TokenTypes);

/// <summary>The EF facts of one field.</summary>
/// <param name="Scalar">True when the path is one EF-mapped scalar property of the entity type, or of an owned or complex type of it.</param>
/// <param name="ForeignKey">The foreign key that the property is in (ownership keys skipped), or null.</param>
internal sealed record AdminEntityFieldModel(bool Scalar, AdminEntityForeignKey? ForeignKey);

/// <summary>A foreign key of a field.</summary>
/// <param name="Simple">True when the property is in exactly one foreign key, that key has one property, and it refers to the primary key of its principal.</param>
/// <param name="Principal">The CLR type of the principal entity type.</param>
internal sealed record AdminEntityForeignKey(bool Simple, Type Principal);

internal sealed partial class AdminEntity<TContext, TEntity>
{
    public override AdminEntityWriteModel? WriteModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = services.CreateScope();
        TContext? context;
        DbContext? owned;
        try
        {
            (context, owned) = Resolve(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }

        using (owned)
        {
            if (context?.Model.FindEntityType(typeof(TEntity)) is not { } entityType || entityType.IsOwned())
            {
                return null;
            }

            var fields = new Dictionary<string, AdminEntityFieldModel>(StringComparer.Ordinal);
            foreach (var field in Fields)
            {
                fields[field.Key] = FieldModel(entityType, field);
            }

            var filters = entityType.GetRootType().GetDeclaredQueryFilters().Select(f => f.Expression).OfType<LambdaExpression>().ToList();
            Expression? scopeExpression = null;
            var scopeFailed = false;
            try
            {
                scopeExpression = ScopeOf(context);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                scopeFailed = true;
            }

            return new AdminEntityWriteModel(fields, filters, scopeExpression, scopeFailed, NavigationReads(entityType), SoftDelete is null ? DeleteDependents(entityType) : [], [.. Tokens(context).Select(p => p.ClrType)]);
        }
    }

    public override Expression? ScopeExpression(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (_scope is null)
        {
            return null;
        }

        var (context, owned) = Required(services);
        using (owned)
        {
            return ScopeOf(context);
        }
    }

    private Expression? ScopeOf(TContext context) => _scope is null ? null : _scope(context.Set<TEntity>()).Expression;

    private static AdminEntityFieldModel FieldModel(IEntityType entityType, AdminEntityMember field)
    {
        if (field.Path is not { Count: > 0 } path)
        {
            return new AdminEntityFieldModel(Scalar: false, ForeignKey: null);
        }

        ITypeBase type = entityType;
        IProperty? property = null;
        for (var i = 0; i < path.Count; i++)
        {
            var name = path[i].Name;
            if (i == path.Count - 1)
            {
                property = type.FindProperty(name);
            }
            else if (type is IEntityType owner && owner.FindNavigation(name) is { ForeignKey.IsOwnership: true, IsOnDependent: false } navigation)
            {
                type = navigation.TargetEntityType;
            }
            else if (type.FindComplexProperty(name) is { } complex)
            {
                type = complex.ComplexType;
            }
            else
            {
                return new AdminEntityFieldModel(Scalar: false, ForeignKey: null);
            }
        }

        if (property is null)
        {
            return new AdminEntityFieldModel(Scalar: false, ForeignKey: null);
        }

        var keys = property.DeclaringType is IEntityType ? property.GetContainingForeignKeys().Where(k => !k.IsOwnership).ToList() : [];
        if (keys.Count == 0)
        {
            return new AdminEntityFieldModel(Scalar: true, ForeignKey: null);
        }

        var simple = keys is [{ Properties.Count: 1 } only] && only.PrincipalKey.IsPrimaryKey();
        return new AdminEntityFieldModel(Scalar: true, new AdminEntityForeignKey(simple, keys[0].PrincipalEntityType.ClrType));
    }

    // A navigation reads its foreign key on the dependent side, else the principal key of the entity.
    private static Dictionary<string, IReadOnlyList<string>> NavigationReads(IEntityType entityType)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var type in new[] { entityType, entityType.GetRootType() }.Distinct())
        {
            foreach (var navigation in type.GetNavigations())
            {
                var key = navigation.ForeignKey;
                var properties = navigation.IsOnDependent ? key.Properties : key.PrincipalKey.Properties;
                result.TryAdd(navigation.Name, [.. properties.Select(p => p.Name)]);
            }

            foreach (var skip in type.GetSkipNavigations())
            {
                result.TryAdd(skip.Name, [.. skip.ForeignKey.PrincipalKey.Properties.Select(p => p.Name)]);
            }
        }

        return result;
    }

    private static List<string> DeleteDependents(IEntityType entityType)
    {
        var result = new List<string>();
        foreach (var type in entityType.GetDerivedTypesInclusive())
        {
            foreach (var key in type.GetReferencingForeignKeys())
            {
                if (key.IsOwnership || !ChangesDependents(key))
                {
                    continue;
                }

                var text = $"{key.DeclaringEntityType.DisplayName()} ({key.DeleteBehavior}{(key.IsRequired ? string.Empty : ", optional")})";
                if (!result.Contains(text, StringComparer.Ordinal))
                {
                    result.Add(text);
                }
            }
        }

        return result;
    }

    // EF on a delete of the principal with tracked dependents: an optional key nulls them with every behavior except
    // ClientNoAction; a required key without a cascade makes the save fail. A behavior that is not known here counts.
    private static bool ChangesDependents(IForeignKey key) => key.DeleteBehavior switch
    {
        DeleteBehavior.ClientNoAction => false,
        DeleteBehavior.ClientSetNull or DeleteBehavior.Restrict or DeleteBehavior.NoAction => !key.IsRequired,
        _ => true,
    };
}
