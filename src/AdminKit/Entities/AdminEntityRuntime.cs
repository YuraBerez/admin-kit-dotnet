using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdminKit.Components;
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
internal sealed partial class AdminEntity<TContext, TEntity> : AdminEntity
    where TContext : DbContext
    where TEntity : class
{
    private static readonly MethodInfo EfProperty = typeof(EF).GetMethod(nameof(EF.Property))!;

    private static readonly Expression Functions = Expression.Property(null, typeof(EF), nameof(EF.Functions));

    private readonly Func<IQueryable<TEntity>, IQueryable<TEntity>>? _scope;
    private readonly LambdaExpression? _title;
    private readonly Expression<Func<TEntity, bool>>? _notDeleted;
    private readonly Expression<Func<TEntity, bool>>? _deleted;
    private readonly IReadOnlyList<Action<TEntity, AdminEntityValidation>> _validators;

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
        SoftDelete = options.SoftDeleteMember;
        SoftDeleteFilter = options.SoftDeleteFilter;
        // A member of another type is a start error (E6); it gets no filter.
        var softDelete = SoftDelete is { ValueType: var type } && (type == typeof(DateTime?) || type == typeof(DateTimeOffset?) || type == typeof(bool));
        _notDeleted = softDelete ? DeletedTest(SoftDelete!, deleted: false) : null;
        _deleted = softDelete ? DeletedTest(SoftDelete!, deleted: true) : null;
        HostActions = [.. options.Actions];
        RowLinks = [.. options.RowLinks];
        ExportMaxRows = options.ExportMaxRows;
        ExportTimeout = options.ExportTimeout;
        _validators = [.. options.Validators];
        HasHandler = options.HandlerType is not null;
        if (HasHandler)
        {
            // A handler writes through Values: a member field without a public setter can be written
            // when it opts in with Editable() (the model check still makes a generated key, a token or
            // a generated value read-only). Other such fields stay display-only.
            foreach (var field in Fields.Where(f => f.Editable && !f.IsComputed && f.Access == AdminEntityAccess.ReadOnly))
            {
                field.Access = AdminEntityAccess.Writable;
            }
        }

        // A column shows the display text of the reference of the field with its key.
        foreach (var column in Columns.Where(c => c.Reference is null))
        {
            column.Reference = Field(column.Key)?.Reference;
        }

        // A column shows the option labels of the select field with its key, and a field shows the chips of the column with its key.
        foreach (var column in Columns.Where(c => c.Select is null))
        {
            column.Select = Field(column.Key)?.Select;
        }

        foreach (var field in Fields.Where(f => f.Chips is null))
        {
            field.Chips = Column(field.Key)?.Chips;
        }

        TitleReads = _title is null ? new HashSet<string>() : AdminEntityExpressions.ReadKeys(_title);
        TitleGetter = _title;
    }

    public override void CheckModel(IServiceProvider services, List<string> errors, IReadOnlyList<AdminEntity> registered)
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

            Discover(entityType, registered);
            foreach (var field in Fields.Where(f => f.Reference is not null))
            {
                field.Reference!.Check(context, entityType, field, $"{Name}: the field '{field.Key}'", errors);
            }

            foreach (var set in Children)
            {
                CheckChildren(entityType, set, errors);
            }

            CheckWrites(entityType, errors);
            CheckHandler(services, errors);

            if (_scope is not null)
            {
                Translates(() => Base(context).ToQueryString(), $"{Name}: the Query scope does not translate to SQL", errors);
            }
        }
    }

    public override IReadOnlySet<MemberInfo>? MappedProperties(IServiceProvider services)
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
            if (context is null)
            {
                return null;
            }

            var mapped = new HashSet<MemberInfo>(AdminMemberComparer.Instance);
            foreach (var type in context.Model.GetEntityTypes())
            {
                AddMapped(type, mapped);
                mapped.UnionWith(type.GetDeclaredNavigations().Select(n => n.PropertyInfo).OfType<MemberInfo>());
                mapped.UnionWith(type.GetDeclaredSkipNavigations().Select(n => n.PropertyInfo).OfType<MemberInfo>());
            }

            return mapped;
        }
    }

    // The properties and the complex properties of a type, and those of its complex types.
    private static void AddMapped(ITypeBase type, HashSet<MemberInfo> mapped)
    {
        mapped.UnionWith(type.GetDeclaredProperties().Select(p => p.PropertyInfo).OfType<MemberInfo>());
        foreach (var complex in type.GetDeclaredComplexProperties())
        {
            if (complex.PropertyInfo is { } info)
            {
                mapped.Add(info);
            }

            AddMapped(complex.ComplexType, mapped);
        }
    }

    public override AdminEntityReference? ReferenceFromTitle(Type keyType)
    {
        if (_title is null)
        {
            return null;
        }

        var parameter = _title.Parameters[0];
        var text = _title.ReturnType == typeof(string) ? _title.Body : Expression.Call(_title.Body, _title.Body.Type.GetMethod(nameof(ToString), Type.EmptyTypes)!);
        var display = Expression.Lambda<Func<TEntity, string?>>(text, parameter);
        return AdminEntityReference.Create(keyType, display, display);
    }

    /// <summary>
    /// The implicit references. A field that has no <c>Reference</c> and no <c>NoReference()</c> gets
    /// one when it is a plain property of the entity that is the only column of a foreign key to a
    /// registered entity of the same context, with a title and a key of the type of the field. Every
    /// other case is skipped without an error and the field stays a plain key: a composite foreign
    /// key, a shadow foreign key (no property, so no field), a property of an owned type, a target that
    /// is not registered or has no title, a self-reference is fine (the display never follows a
    /// reference, so there is no recursion and a cycle between two entities is fine too). A column
    /// with the key of the field shares its reference. A select field (<c>.Option</c>, <c>.Options</c>) is skipped.
    /// </summary>
    private void Discover(IEntityType entityType, IReadOnlyList<AdminEntity> registered)
    {
        foreach (var field in Fields.Where(f => f.Reference is null && !f.NoReference && f.Select is null))
        {
            if (field.Path is not [PropertyInfo property] || entityType.FindProperty(property.Name) is not { } efProperty)
            {
                continue;
            }

            var keys = efProperty.GetContainingForeignKeys().ToList();
            if (keys.Count != 1 || keys[0].Properties.Count != 1 || keys[0].PrincipalKey.Properties.Count != 1)
            {
                continue;
            }

            var principal = keys[0].PrincipalKey.Properties[0];
            var keyType = Nullable.GetUnderlyingType(field.ValueType) ?? field.ValueType;
            if (keys[0].PrincipalEntityType.IsOwned() || (Nullable.GetUnderlyingType(principal.ClrType) ?? principal.ClrType) != keyType)
            {
                continue;
            }

            var target = registered.FirstOrDefault(t => t.EntityType == keys[0].PrincipalEntityType.ClrType && t.ContextType == ContextType);
            if (target?.ReferenceFromTitle(field.ValueType) is not { } reference)
            {
                continue;
            }

            reference.Target = target;
            field.Reference = reference;
            foreach (var column in Columns.Where(c => c.Reference is null && string.Equals(c.Key, field.Key, StringComparison.Ordinal)))
            {
                column.Reference = reference;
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
            var rows = Base(context, query.Deleted);
            rows = Search(context, rows, query.Search);
            rows = Filter(context, rows, query.Filters);
            long? total = Count == AdminEntityCount.Exact ? await rows.LongCountAsync(cancellationToken).ConfigureAwait(false) : null;
            rows = Sort(rows, query, key);
            var page = await Project(rows.Skip(query.PageIndex * query.PageSize).Take(query.PageSize + 1), key, [], Columns, sensitive: false)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var hasMore = page.Count > query.PageSize;
            var values = page.Take(query.PageSize).Select(v => (Id: IdText(v[0]), Values: Mask(v.Skip(1), Columns, sensitive: false))).ToList();
            await DisplayAsync(context, Columns, values.Select(v => v.Values).ToList(), query.HiddenReferences, cancellationToken).ConfigureAwait(false);
            var result = values.Select(v => new AdminEntityRow(v.Id, v.Values)).ToList();
            return new AdminEntityPage(result, total, hasMore);
        }
    }

    public override IQueryable ReadableRows(DbContext context) => Base((TContext)context);

    public override async Task<AdminEntityRecord?> FindAsync(IServiceProvider services, string id, bool sensitive, CancellationToken cancellationToken, IReadOnlySet<AdminEntityReference>? hidden = null)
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
            var tokens = Tokens(context);
            var extra = new List<LambdaExpression>();
            if (_title is not null)
            {
                extra.Add(_title);
            }

            extra.AddRange(tokens.Select(t => Expression.Lambda(KeyAccess(parameter, t), parameter)));
            var values = await Project(one, key, extra, DetailMembers, sensitive).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (values is null)
            {
                return null;
            }

            var titles = _title is null ? 0 : 1;
            var version = tokens.Count == 0 ? null : values.Skip(1 + titles).Take(tokens.Count).ToList();

            var children = new List<AdminEntityChildRows>(Children.Count);
            foreach (var set in Children)
            {
                children.Add(await set.LoadAsync(one, context.Model, cancellationToken).ConfigureAwait(false));
            }

            var title = _title is null ? null : AdminEntityValues.Invariant(values[1]);
            var shown = Mask(values.Skip(1 + extra.Count), DetailMembers, sensitive);
            await DisplayAsync(context, DetailMembers, [shown], hidden, cancellationToken).ConfigureAwait(false);
            return new AdminEntityRecord(IdText(values[0]), title, shown, children, version);
        }
    }

    public override async Task<AdminPickerPage> SearchReferenceAsync(IServiceProvider services, AdminEntityMember field, string? text, int skip, int take, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(field);
        var reference = field.Reference ?? throw new ArgumentException($"The field '{field.Key}' has no reference.", nameof(field));
        var (context, owned) = Required(services);
        using (owned)
        {
            return await reference.SearchAsync(context, text, skip, take, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Replaces the keys of the reference members in the rows with <see cref="AdminEntityDisplay"/>
    /// values: one query for each reference member over the keys of all rows. A masked value stays
    /// masked; a hidden reference (no read permission on its target) gets no display text.
    /// </summary>
    private static async Task DisplayAsync(TContext context, IReadOnlyList<AdminEntityMember> members, IReadOnlyList<List<object?>> rows, IReadOnlySet<AdminEntityReference>? hidden, CancellationToken cancellationToken)
    {
        for (var i = 0; i < members.Count; i++)
        {
            if (members[i].Reference is not { } reference)
            {
                continue;
            }

            var keys = rows.Select(r => r[i]).Where(v => v is not null && !ReferenceEquals(v, AdminEntityValues.Masked)).Select(v => v!).ToList();
            if (keys.Count == 0)
            {
                continue;
            }

            var isHidden = hidden?.Contains(reference) == true;
            var texts = isHidden
                ? new Dictionary<object, string?>()
                : await reference.DisplayAsync(context, keys, cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (row[i] is { } key && !ReferenceEquals(key, AdminEntityValues.Masked))
                {
                    row[i] = new AdminEntityDisplay(key, texts.TryGetValue(key, out var text) ? text : null, isHidden);
                }
            }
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

    private IQueryable<TEntity> Base(TContext context, bool deleted = false) => Rows(context, tracked: false, deleted);

    /// <summary>
    /// The read pipeline base: the host query filters, the base scope and the soft-delete filter (not
    /// deleted). The tracking mode is set last, so a host default of <c>NoTracking</c> or an
    /// <c>AsNoTracking()</c> in <c>e.Query</c> does not stop a write from saving its changes.
    /// <paramref name="deleted"/> (an entity with <see cref="AdminEntity.CanRestore"/> only) gives the
    /// deleted rows instead: it ignores only the named host filter of the soft delete; the other host
    /// filters and the base scope stay on.
    /// </summary>
    private IQueryable<TEntity> Rows(TContext context, bool tracked, bool deleted = false)
    {
        IQueryable<TEntity> rows = context.Set<TEntity>();
        if (deleted)
        {
            if (!CanRestore || _deleted is null)
            {
                throw new InvalidOperationException($"The entity '{Key}' has no named soft-delete filter; it does not show deleted rows.");
            }

            rows = rows.IgnoreQueryFilters([SoftDeleteFilter!]);
        }

        rows = _scope is null ? rows : _scope(rows);
        var test = deleted ? _deleted : _notDeleted;
        rows = test is null ? rows : rows.Where(test);
        return tracked ? rows.AsTracking() : rows.AsNoTracking();
    }

    /// <summary><c>e =&gt; e.DeletedAt == null</c> or <c>e =&gt; !e.IsDeleted</c>; with <paramref name="deleted"/> the opposite.</summary>
    private static Expression<Func<TEntity, bool>> DeletedTest(AdminEntityMember member, bool deleted)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var body = AdminEntityExpressions.Bind(member.Getter, parameter);
        Expression test = body.Type == typeof(bool)
            ? deleted ? body : Expression.Not(body)
            : deleted ? Expression.NotEqual(body, Expression.Constant(null, body.Type)) : Expression.Equal(body, Expression.Constant(null, body.Type));
        return Expression.Lambda<Func<TEntity, bool>>(test, parameter);
    }

    public override async Task<bool> ExistsAsync(IServiceProvider services, string id, CancellationToken cancellationToken, bool deleted = false)
    {
        var (context, owned) = Required(services);
        using (owned)
        {
            var key = KeyOf(context);
            return ParseId(key.ClrType, id) is { } value
                && await Base(context, deleted).Where(KeyIs(key, value)).AnyAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The rows of one batch of display texts of the references in an export.</summary>
    private const int ExportBatch = 500;

    public override async IAsyncEnumerable<IReadOnlyList<object?>> ExportAsync(IServiceProvider services, AdminEntityQuery query, int take, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var columns = ExportColumns;
        var (context, owned) = Required(services);
        using (owned)
        {
            var key = KeyOf(context);
            var rows = Filter(context, Search(context, Base(context, query.Deleted), query.Search), query.Filters);
            rows = Sort(rows, query, key).Take(take);
            var stream = Project(rows, key, [], columns, sensitive: false).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false);
            if (!columns.Any(c => c.Reference is not null))
            {
                await foreach (var values in stream)
                {
                    // The first value is the key, which is not a column.
                    yield return new ArraySegment<object?>(values, 1, values.Length - 1);
                }

                yield break;
            }

            // The display texts of the references come from a second context (a second connection):
            // the export query keeps its reader open while it streams. Same rules as the list: the
            // target's read pipeline base, and no text for a target that the admin may not read.
            await using var lookupScope = services.CreateAsyncScope();
            var (lookup, lookupOwned) = Required(lookupScope.ServiceProvider);
            using (lookupOwned)
            {
                var batch = new List<List<object?>>(ExportBatch);
                await foreach (var values in stream)
                {
                    batch.Add([.. values.Skip(1)]);
                    if (batch.Count == ExportBatch)
                    {
                        await DisplayAsync(lookup, columns, batch, query.HiddenReferences, cancellationToken).ConfigureAwait(false);
                        foreach (var row in batch)
                        {
                            yield return row;
                        }

                        batch.Clear();
                    }
                }

                await DisplayAsync(lookup, columns, batch, query.HiddenReferences, cancellationToken).ConfigureAwait(false);
                foreach (var row in batch)
                {
                    yield return row;
                }
            }
        }
    }

    /// <summary><c>e =&gt; EF.Property(e, key) == value</c>, with the value as a parameter.</summary>
    private static Expression<Func<TEntity, bool>> KeyIs(IProperty key, object value)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        return Expression.Lambda<Func<TEntity, bool>>(Expression.Equal(KeyAccess(parameter, key), Box(value, key.ClrType)), parameter);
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

    internal static string LikePattern(string text) => AdminEntityExpressions.LikePattern(text);

    private static MethodCallExpression Like(DbContext context, Expression body, string text) =>
        Expression.Call(AdminEntityExpressions.LikeMethod(context), Functions, body, Box(LikePattern(text), typeof(string)), Expression.Constant("\\"));

    private IQueryable<TEntity> Search(DbContext context, IQueryable<TEntity> rows, string? text)
    {
        var columns = Columns.Where(c => c.Searchable).ToList();
        if (text is null || columns.Count == 0)
        {
            return rows;
        }

        var parameter = Expression.Parameter(typeof(TEntity), "e");
        var any = columns.Select(c => (Expression)Like(context, AdminEntityExpressions.Bind(c.Getter, parameter), text)).Aggregate(Expression.OrElse);
        return rows.Where(Expression.Lambda<Func<TEntity, bool>>(any, parameter));
    }

    private IQueryable<TEntity> Filter(DbContext context, IQueryable<TEntity> rows, IReadOnlyDictionary<string, AdminEntityFilterValue> filters)
    {
        foreach (var (key, filter) in filters)
        {
            var column = Column(key)!;
            var parameter = Expression.Parameter(typeof(TEntity), "e");
            var body = AdminEntityExpressions.Bind(column.Getter, parameter);
            Expression? condition = column.FilterKind switch
            {
                AdminFilterKind.Contains => Like(context, body, (string)filter.Value!),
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
        var column = query.SortBy is not null ? Column(query.SortBy) : query.KeyOrder ? null : Columns.FirstOrDefault(c => c.DefaultSort);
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
            Translates(() => Base(context).Where(Expression.Lambda<Func<TEntity, bool>>(Like(context, body, "x"), parameter)).ToQueryString(), where, errors);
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
            Metadata(member, property);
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

    /// <summary>
    /// The validation rules of the EF property (required, length, precision) and its write access:
    /// a key is written on create only when the database does not generate it; a store-generated
    /// value and a concurrency token are never written.
    /// </summary>
    private static void Metadata(AdminEntityMember member, IReadOnlyProperty property)
    {
        member.ModelRequired = !property.IsNullable;
        member.ModelMaxLength = property.GetMaxLength();
        member.ModelPrecision = property.GetPrecision();
        member.ModelScale = property.GetScale();
        if (member.Access == AdminEntityAccess.ReadOnly)
        {
            return;
        }

        if (property.IsKey())
        {
            member.Access = property.ValueGenerated == ValueGenerated.Never ? AdminEntityAccess.CreateOnly : AdminEntityAccess.ReadOnly;
        }
        else if (property.IsConcurrencyToken || property.ValueGenerated is ValueGenerated.OnUpdate or ValueGenerated.OnAddOrUpdate)
        {
            member.Access = AdminEntityAccess.ReadOnly;
        }
    }

    /// <summary>E4 (create needs a public parameterless constructor; a write operation needs a writable field) and E6 (the soft-delete member and filter).</summary>
    private void CheckWrites(IEntityType entityType, List<string> errors)
    {
        if (Has(AdminEntityOperations.Create) && !HasHandler && typeof(TEntity).GetConstructor(Type.EmptyTypes) is null)
        {
            errors.Add($"{Name}: Create needs a public parameterless constructor of {typeof(TEntity).Name}.");
        }

        var hint = HasHandler ? " Mark a field without a public setter with Editable() to write it through the handler." : string.Empty;
        if (Has(AdminEntityOperations.Create) && !WritableFields(create: true).Any())
        {
            errors.Add($"{Name}: Create needs at least one field that the form can write.{hint}");
        }

        if (Has(AdminEntityOperations.Update) && !WritableFields(create: false).Any())
        {
            errors.Add($"{Name}: Update needs at least one field that the form can write.{hint}");
        }

        foreach (var field in Fields.Where(f => f.Editable && (!HasHandler || f.IsComputed)))
        {
            errors.Add($"{Name}: the field '{field.Key}' has Editable(), which is for a member field of an entity with UseHandler.");
        }

        if (SoftDelete is { } member)
        {
            var name = $"{Name}: the SoftDelete member '{member.Key}'";
            CheckMember(entityType, member, name, errors);
            if (!HasHandler && (member.Path is not { } path || path[^1] is not PropertyInfo { SetMethod.IsPublic: true }))
            {
                errors.Add($"{name} has no public setter.");
            }

            if (Fields.Any(f => f.Key == member.Key && f.Access != AdminEntityAccess.ReadOnly))
            {
                errors.Add($"{name} is also a field that the form can write. A delete sets it; register the field without write access, or do not register it.");
            }

            if (SoftDeleteFilter is { } filter && entityType.GetRootType().FindDeclaredQueryFilter(filter) is null)
            {
                errors.Add($"{Name}: SoftDelete names the query filter '{filter}', which the model of {typeof(TContext).Name} does not have.");
            }
        }
    }

    /// <summary>E8: the handler of <c>UseHandler</c> is registered with the entity key, and the entity enables a write.</summary>
    private void CheckHandler(IServiceProvider services, List<string> errors)
    {
        if (!HasHandler)
        {
            return;
        }

        if (services.GetService<IServiceProviderIsKeyedService>() is { } keyed && !keyed.IsKeyedService(typeof(IAdminEntityHandler<TEntity>), Key))
        {
            errors.Add($"{Name}: UseHandler needs a keyed service IAdminEntityHandler<{typeof(TEntity).Name}> with the key '{Key}'. AddEntity registers it; do not remove it.");
        }

        if (!Has(AdminEntityOperations.Create) && !Has(AdminEntityOperations.Update) && !Has(AdminEntityOperations.Delete))
        {
            errors.Add($"{Name}: UseHandler needs Create, Update or Delete in Operations.");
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
