using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>
/// The typed runtime of one entity. Every call resolves <typeparamref name="TContext"/> from the
/// services of the caller (a child scope per call: a context, a pooled context or a context
/// factory), reads with <c>AsNoTracking</c> through the host query filters and the base scope, and
/// projects only the registered members. Filter and search values are parameters (a captured box),
/// never SQL text.
/// </summary>
internal sealed class AdminEntity<TContext, TEntity> : AdminEntity
    where TContext : DbContext
    where TEntity : class
{
    private static readonly MethodInfo EfProperty = typeof(EF).GetMethod(nameof(EF.Property))!;

    private static readonly MethodInfo ILike = typeof(NpgsqlDbFunctionsExtensions).GetMethod(
        nameof(NpgsqlDbFunctionsExtensions.ILike),
        [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)])!;

    private static readonly Expression Functions = Expression.Property(null, typeof(EF), nameof(EF.Functions));

    private readonly Func<IQueryable<TEntity>, IQueryable<TEntity>>? _scope;
    private readonly LambdaExpression? _title;

    public AdminEntity(string key, AdminEntityOptions<TEntity> options)
        : base(key, typeof(TContext), typeof(TEntity))
    {
        ArgumentNullException.ThrowIfNull(options);
        DisplayName = options.DisplayName ?? string.Empty;
        Strings = options.Strings;
        Icon = options.Icon;
        Order = options.Order;
        MenuGroup = options.MenuGroup;
        Operations = options.Operations;
        Count = options.Count;
        Timeout = options.Timeout;
        Columns = [.. options.Columns];
        Fields = [.. options.Fields];
        Children = [.. options.ChildSets];
        SensitiveKeys = new HashSet<string>(options.SensitiveKeys, StringComparer.Ordinal);
        PermissionOverrides = new Dictionary<AdminEntityOperations, (AdminBuiltInRoles, bool)>(options.Permissions);
        RegistrationErrors = [.. options.Errors];
        _scope = options.Scope;
        _title = options.TitleExpression;
        TitleReads = _title is null ? new HashSet<string>() : AdminEntityExpressions.ReadKeys(_title);
    }

    public override void CheckModel(IServiceProvider services, List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(errors);
        using var scope = services.CreateScope();
        TContext? context;
        DbContext? owned;
        try
        {
            (context, owned) = Resolve(scope.ServiceProvider);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            errors.Add($"{Name}: the context {typeof(TContext).FullName} cannot be created: {ex.Message}");
            return;
        }

        using (owned)
        {
            if (context is null)
            {
                errors.Add($"{Name}: the context {typeof(TContext).FullName} is not registered. Register it with AddDbContext, AddDbContextPool or AddDbContextFactory.");
                return;
            }

            var entityType = context.Model.FindEntityType(typeof(TEntity));
            if (entityType is null || entityType.IsOwned())
            {
                errors.Add($"{Name}: {typeof(TEntity).FullName} is not an entity type of {typeof(TContext).FullName} (an owned type is not one).");
                return;
            }

            if (entityType.FindPrimaryKey() is not { Properties: [var key] } || !IsKeyType(key.ClrType))
            {
                errors.Add($"{Name}: the entity needs exactly one key property of type Guid, int, long or string. Composite keys are not supported.");
            }

            foreach (var member in Columns.Concat(Fields))
            {
                CheckMember(entityType, member, $"{Name}: the member '{member.Key}'", errors);
                if (member.IsComputed && (member.Sortable || member.Searchable || member.Filter is not null) && member.Kind != AdminEntityKind.Unsupported)
                {
                    CheckTranslation(context, member, errors);
                }
            }

            foreach (var set in Children)
            {
                CheckChildren(entityType, set, errors);
            }

            if (_scope is not null)
            {
                Translates(() => Base(context).ToQueryString(), $"{Name}: the Query scope does not translate to SQL", errors);
            }
        }
    }

    public override async Task<AdminEntityPage> QueryAsync(IServiceProvider services, AdminEntityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (context, owned) = Required(services);
        using (owned)
        {
            var key = KeyOf(context);
            var rows = Base(context);
            rows = Search(rows, query.Search);
            rows = Filter(rows, query.Filters);
            long? total = Count == AdminEntityCount.Exact ? await rows.LongCountAsync(cancellationToken).ConfigureAwait(false) : null;
            rows = Sort(rows, query, key);
            var page = await Project(rows.Skip(query.PageIndex * query.PageSize).Take(query.PageSize + 1), key, [], Columns, sensitive: false)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var hasMore = page.Count > query.PageSize;
            var result = page.Take(query.PageSize).Select(v => new AdminEntityRow(IdText(v[0]), Mask(v.Skip(1), Columns, sensitive: false))).ToList();
            return new AdminEntityPage(result, total, hasMore);
        }
    }

    public override async Task<AdminEntityRecord?> FindAsync(IServiceProvider services, string id, bool sensitive, CancellationToken cancellationToken)
    {
        var (context, owned) = Required(services);
        using (owned)
        {
            var key = KeyOf(context);
            if (ParseId(key.ClrType, id) is not { } value)
            {
                return null;
            }

            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var match = Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(KeyAccess(parameter, key), Box(value, key.ClrType)), parameter);
            var one = Base(context).Where(match);
            var extra = _title is null ? [] : new[] { _title };
            var values = await Project(one, key, extra, DetailMembers, sensitive).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (values is null)
            {
                return null;
            }

            var children = new List<AdminEntityChildRows>(Children.Count);
            foreach (var set in Children)
            {
                children.Add(await set.LoadAsync(one, context.Model, cancellationToken).ConfigureAwait(false));
            }

            var title = _title is null ? null : AdminEntityValues.Invariant(values[1]);
            return new AdminEntityRecord(IdText(values[0]), title, Mask(values.Skip(1 + extra.Length), DetailMembers, sensitive), children);
        }
    }

    /// <summary>The context from the services: a registered context (also a pooled one), else a new one from the factory (the caller disposes it).</summary>
    private static (TContext? Context, DbContext? Owned) Resolve(IServiceProvider services)
    {
        if (services.GetService<TContext>() is { } context)
        {
            return (context, null);
        }

        if (services.GetService<IDbContextFactory<TContext>>() is { } factory)
        {
            var created = factory.CreateDbContext();
            return (created, created);
        }

        return (null, null);
    }

    private static (TContext Context, DbContext? Owned) Required(IServiceProvider services) =>
        Resolve(services) is ({ } context, var owned)
            ? (context, owned)
            : throw new InvalidOperationException($"The context {typeof(TContext).FullName} is not registered.");

    private static bool IsKeyType(Type type) => type == typeof(Guid) || type == typeof(int) || type == typeof(long) || type == typeof(string);

    private static IProperty KeyOf(DbContext context) =>
        context.Model.FindEntityType(typeof(TEntity))?.FindPrimaryKey() is { Properties: [var key] } && IsKeyType(key.ClrType)
            ? key
            : throw new InvalidOperationException($"{typeof(TEntity).FullName} has no single key property of a supported type.");

    private static MethodCallExpression KeyAccess(Expression parameter, IProperty key) =>
        Expression.Call(EfProperty.MakeGenericMethod(key.ClrType), parameter, Expression.Constant(key.Name));

    private static object? ParseId(Type type, string? id)
    {
        if (id is not { Length: > 0 and <= 200 })
        {
            return null;
        }

        if (type == typeof(string))
        {
            return id;
        }

        if (type == typeof(Guid))
        {
            return Guid.TryParseExact(id, "D", out var guid) ? guid : null;
        }

        if (type == typeof(int))
        {
            return int.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;
        }

        return long.TryParse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var big) ? big : null;
    }

    private static string IdText(object? value) => value switch
    {
        Guid guid => guid.ToString("D"),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>A parameter of the query: a member of a box, which EF Core sends as a parameter, never as SQL text.</summary>
    internal static Expression Box(object? value, Type type) =>
        (Expression)BoxMethod.MakeGenericMethod(type).Invoke(null, [value])!;

    private static readonly MethodInfo BoxMethod = typeof(AdminEntity<TContext, TEntity>).GetMethod(nameof(BoxOf), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static MemberExpression BoxOf<T>(object? value) =>
        Expression.Field(Expression.Constant(new StrongBox<T>((T)value!)), nameof(StrongBox<T>.Value));

    private static List<object?> Mask(IEnumerable<object?> values, IReadOnlyList<AdminEntityMember> members, bool sensitive) =>
        values.Select((v, i) => members[i].Sensitive && !sensitive ? AdminEntityValues.Masked : v).ToList();

    private IQueryable<TEntity> Base(TContext context)
    {
        var rows = context.Set<TEntity>().AsNoTracking();
        return _scope is null ? rows : _scope(rows);
    }

    private static IQueryable<object?[]> Project(IQueryable<TEntity> rows, IProperty key, IEnumerable<LambdaExpression> extra, IReadOnlyList<AdminEntityMember> members, bool sensitive)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var items = new List<Expression> { Expression.Convert(KeyAccess(parameter, key), typeof(object)) };
        items.AddRange(extra.Select(e => Expression.Convert(AdminEntityExpressions.Bind(e, parameter), typeof(object))));

        // A sensitive member that the caller may not see is not loaded.
        items.AddRange(members.Select(m => m.Sensitive && !sensitive
            ? (Expression)Expression.Constant(null, typeof(object))
            : Expression.Convert(AdminEntityExpressions.Bind(m.Getter, parameter), typeof(object))));
        return rows.Select(Expression.Lambda<Func<TEntity, object?[]>>(Expression.NewArrayInit(typeof(object), items), parameter));
    }

    internal static string LikePattern(string text) =>
        "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";

    private static MethodCallExpression Like(Expression body, string text) =>
        Expression.Call(ILike, Functions, body, Box(LikePattern(text), typeof(string)), Expression.Constant("\\"));

    private IQueryable<TEntity> Search(IQueryable<TEntity> rows, string? text)
    {
        var columns = Columns.Where(c => c.Searchable).ToList();
        if (text is null || columns.Count == 0)
        {
            return rows;
        }

        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var any = columns.Select(c => (Expression)Like(AdminEntityExpressions.Bind(c.Getter, parameter), text)).Aggregate(Expression.OrElse);
        return rows.Where(Expression.Lambda<Func<TEntity, bool>>(any, parameter));
    }

    private IQueryable<TEntity> Filter(IQueryable<TEntity> rows, IReadOnlyDictionary<string, AdminEntityFilterValue> filters)
    {
        foreach (var (key, filter) in filters)
        {
            var column = Column(key)!;
            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var body = AdminEntityExpressions.Bind(column.Getter, parameter);
            Expression? condition = column.FilterKind switch
            {
                AdminFilterKind.Contains => Like(body, (string)filter.Value!),
                AdminFilterKind.Exact => Expression.Equal(body, Box(filter.Value, body.Type)),
                _ => Range(body, filter),
            };
            if (condition is not null)
            {
                rows = rows.Where(Expression.Lambda<Func<TEntity, bool>>(condition, parameter));
            }
        }

        return rows;
    }

    private static Expression? Range(Expression body, AdminEntityFilterValue filter)
    {
        Expression? min = filter.Min is null ? null : Expression.GreaterThanOrEqual(body, Box(filter.Min, body.Type));
        Expression? max = filter.Max is null ? null : Expression.LessThanOrEqual(body, Box(filter.Max, body.Type));
        return min is not null && max is not null ? Expression.AndAlso(min, max) : min ?? max;
    }

    private IQueryable<TEntity> Sort(IQueryable<TEntity> rows, AdminEntityQuery query, IProperty key)
    {
        var column = query.SortBy is not null ? Column(query.SortBy) : Columns.FirstOrDefault(c => c.DefaultSort);
        var descending = query.SortBy is not null ? query.SortDescending : column?.DefaultDescending ?? false;
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var expression = rows.Expression;
        if (column is not null)
        {
            var body = AdminEntityExpressions.Bind(column.Getter, parameter);
            expression = Expression.Call(typeof(Queryable), descending ? nameof(Queryable.OrderByDescending) : nameof(Queryable.OrderBy), [typeof(TEntity), body.Type], expression, Expression.Quote(Expression.Lambda(body, parameter)));
        }

        // The key is the last sort, so the order of equal values is stable across pages.
        var keyBody = KeyAccess(parameter, key);
        var method = column is null ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy);
        expression = Expression.Call(typeof(Queryable), method, [typeof(TEntity), keyBody.Type], expression, Expression.Quote(Expression.Lambda(keyBody, parameter)));
        return rows.Provider.CreateQuery<TEntity>(expression);
    }

    private void CheckTranslation(TContext context, AdminEntityMember member, List<string> errors)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var body = AdminEntityExpressions.Bind(member.Getter, parameter);
        var where = $"{Name}: the computed member '{member.Key}' does not translate to SQL; a sort, a filter or a search needs SQL";
        if (member.Sortable)
        {
            Translates(() => Base(context).Provider.CreateQuery<TEntity>(Expression.Call(typeof(Queryable), nameof(Queryable.OrderBy), [typeof(TEntity), body.Type], Base(context).Expression, Expression.Quote(Expression.Lambda(body, parameter)))).ToQueryString(), where, errors);
        }

        if (member.Searchable && member.Underlying == typeof(string))
        {
            Translates(() => Base(context).Where(Expression.Lambda<Func<TEntity, bool>>(Like(body, "x"), parameter)).ToQueryString(), where, errors);
        }

        if (member.Filter is not null)
        {
            var sample = member.Underlying.IsValueType ? Activator.CreateInstance(member.Underlying) : string.Empty;
            Translates(() => Base(context).Where(Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(body, Box(sample, body.Type)), parameter)).ToQueryString(), where, errors);
        }
    }

    private static void Translates(Func<string> query, string error, List<string> errors)
    {
        try
        {
            _ = query();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            if (!errors.Contains(error))
            {
                errors.Add(error + ".");
            }
        }
    }

    /// <summary>E3: a member maps to a mapped, non-shadow property of the entity, an owned type or a complex type; its kind is supported.</summary>
    internal static void CheckMember(ITypeBase type, AdminEntityMember member, string name, List<string> errors)
    {
        if (member.Path is { } path)
        {
            ITypeBase? current = type;
            IReadOnlyProperty? property = null;
            for (var i = 0; i < path.Count && current is not null; i++)
            {
                var segment = path[i].Name;
                if (i == path.Count - 1)
                {
                    property = current.FindProperty(segment);
                }
                else if (current is IEntityType entity && entity.FindNavigation(segment) is { IsCollection: false } navigation && navigation.TargetEntityType.IsOwned())
                {
                    current = navigation.TargetEntityType;
                }
                else
                {
                    current = current.FindComplexProperty(segment) is { IsCollection: false } complex ? complex.ComplexType : null;
                }
            }

            if (property is null || property.IsShadowProperty())
            {
                errors.Add($"{name} is not a mapped property of the entity or of an owned type. Use a computed member for another value.");
                return;
            }

            var columnType = (property as IProperty)?.GetColumnType();
            if (member.Underlying == typeof(string) && (member.ForceJson || columnType is "json" or "jsonb"))
            {
                member.Kind = AdminEntityKind.Json;
            }

            member.LocalTimestamp = member.Underlying == typeof(DateTime) && columnType is "timestamp without time zone" or "timestamp";
        }
        else if (member.Underlying == typeof(string) && member.ForceJson)
        {
            member.Kind = AdminEntityKind.Json;
        }

        if (member.Kind == AdminEntityKind.Unsupported)
        {
            errors.Add($"{name} has the type {member.ValueType.Name}, which the admin does not support. Use a computed member that returns a supported type.");
        }
    }

    private void CheckChildren(IEntityType entityType, AdminEntityChildSet set, List<string> errors)
    {
        var name = $"{Name}: the children '{set.Key}'";
        IEntityType? target = entityType.FindNavigation(set.Navigation) is { IsCollection: true } navigation ? navigation.TargetEntityType
            : entityType.FindSkipNavigation(set.Navigation) is { IsCollection: true } skip ? skip.TargetEntityType
            : null;
        if (target is null)
        {
            errors.Add($"{name}: '{set.Navigation}' is not a collection navigation of the entity.");
            return;
        }

        if (set.Columns.Count == 0)
        {
            errors.Add($"{name} has no column.");
        }

        foreach (var column in set.Columns)
        {
            CheckMember(target, column, $"{name}: the column '{column.Key}'", errors);
        }
    }
}

/// <summary>The typed loader of one child collection.</summary>
internal sealed class AdminEntityChildSet<TEntity, TChild>(string key, string navigation, Expression<Func<TEntity, IEnumerable<TChild>>> items)
    : AdminEntityChildSet(key, navigation)
    where TEntity : class
    where TChild : class
{
    private static readonly MethodInfo EfProperty = typeof(EF).GetMethod(nameof(EF.Property))!;

    public override Type ChildType => typeof(TChild);

    public override string Navigation { get; } = navigation;

    public override async Task<AdminEntityChildRows> LoadAsync(IQueryable one, IModel model, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        var rows = ((IQueryable<TEntity>)one).SelectMany(items);

        // The child key is the order, so the first rows are the same on every load. The key of an
        // owned collection is the owner key and an ordinal (often shadow properties: EF.Property reads them).
        var parameter = Expression.Parameter(typeof(TChild), "c");
        var first = true;
        foreach (var property in KeyOf(model))
        {
            var body = Expression.Call(EfProperty.MakeGenericMethod(property.ClrType), parameter, Expression.Constant(property.Name));
            rows = rows.Provider.CreateQuery<TChild>(Expression.Call(typeof(Queryable), first ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy), [typeof(TChild), body.Type], rows.Expression, Expression.Quote(Expression.Lambda(body, parameter))));
            first = false;
        }

        var values = Expression.NewArrayInit(typeof(object), Columns.Select(c => Expression.Convert(AdminEntityExpressions.Bind(c.Getter, parameter), typeof(object))));
        var list = await rows.Take(Limit + 1).Select(Expression.Lambda<Func<TChild, object?[]>>(values, parameter)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminEntityChildRows(this, list.Take(Limit).Select(r => (IReadOnlyList<object?>)r).ToList(), list.Count > Limit);
    }

    /// <summary>
    /// The key properties of the child type, found through the navigation of the owner: an owned
    /// type has no entity type of its own CLR type in the model (it is named by its navigation).
    /// </summary>
    internal IReadOnlyList<IProperty> KeyOf(IModel model)
    {
        var owner = model.FindEntityType(typeof(TEntity));
        var target = owner?.FindNavigation(Navigation)?.TargetEntityType
            ?? owner?.FindSkipNavigation(Navigation)?.TargetEntityType
            ?? model.FindEntityType(typeof(TChild));
        return target?.FindPrimaryKey()?.Properties ?? [];
    }
}
