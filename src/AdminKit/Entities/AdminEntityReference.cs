using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdminKit.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AdminKit.Entities;

/// <summary>
/// A reference value of the list or the detail page: the key, and the display text of the target row.
/// The text is null when the row was not found, or when the admin may not read the target
/// (<paramref name="Hidden"/>: then the page shows only the short key, never "deleted").
/// </summary>
internal sealed record AdminEntityDisplay(object Key, string? Text, bool Hidden = false);

/// <summary>
/// The target of a foreign key field (<c>.Reference&lt;TTarget&gt;(display, search)</c>). It reads
/// the target rows through the context of the entity, without tracking, with the host query
/// filters, and also with the base scope of the target when the target is a registered entity:
/// a search for the picker (one page of at most <see cref="MaxPageSize"/> rows, <c>ILIKE</c> with an escaped
/// pattern), and the display texts of a set of keys for the list and the detail page (one query).
/// </summary>
internal abstract class AdminEntityReference
{
    /// <summary>The rows of one search page when the caller gives no size.</summary>
    public const int DefaultPageSize = 10;

    /// <summary>The most rows of one search page.</summary>
    public const int MaxPageSize = 25;

    public abstract Type TargetType { get; }

    /// <summary>
    /// The registered entity of the target type in the same context, or null. Set when the catalog
    /// is built. With a target, the reads use its base scope (host query filters, its <c>e.Query</c>,
    /// not soft-deleted) and the admin needs its read permission; without one, only the host query
    /// filters apply.
    /// </summary>
    public AdminEntity? Target { get; set; }

    /// <summary>The name of the principal key property of the foreign key, set by the model check (E5).</summary>
    public string? PrincipalKey { get; protected set; }

    /// <param name="valueType">The type of the foreign key member (maybe nullable).</param>
    /// <param name="display">The display text of a target row.</param>
    /// <param name="search">The text that the search matches.</param>
    public static AdminEntityReference Create<TTarget>(Type valueType, Expression<Func<TTarget, string?>> display, Expression<Func<TTarget, string?>> search)
        where TTarget : class
    {
        ArgumentNullException.ThrowIfNull(valueType);
        var key = Nullable.GetUnderlyingType(valueType) ?? valueType;
        var type = typeof(AdminEntityReference<,>).MakeGenericType(typeof(TTarget), key);
        return (AdminEntityReference)Activator.CreateInstance(type, display, search)!;
    }

    /// <summary>The member keys of the target that the display and the search expressions read (for the E9 check).</summary>
    public abstract IReadOnlySet<string> Reads { get; }

    /// <summary>The display and the search expressions (<c>TTarget -&gt; string</c>).</summary>
    public abstract IReadOnlyList<LambdaExpression> Expressions { get; }

    /// <summary>E5: the member is a foreign key to the target in the model of the context, and the expressions translate to SQL.</summary>
    public abstract void Check(DbContext context, IEntityType owner, AdminEntityMember member, string name, List<string> errors);

    /// <summary>
    /// One page of the rows whose search text contains <paramref name="text"/> (all rows for null), in
    /// display order: <paramref name="take"/> rows after <paramref name="skip"/>, and whether more follow.
    /// </summary>
    public abstract Task<AdminPickerPage> SearchAsync(DbContext context, string? text, int skip, int take, CancellationToken cancellationToken);

    /// <summary>The display texts of the target rows with these keys (a key that is not found is not in the result).</summary>
    public abstract Task<IReadOnlyDictionary<object, string?>> DisplayAsync(DbContext context, IReadOnlyCollection<object> keys, CancellationToken cancellationToken);
}

/// <summary>The typed reference: <typeparamref name="TKey"/> is the foreign key type without nullable.</summary>
internal sealed class AdminEntityReference<TTarget, TKey>(Expression<Func<TTarget, string?>> display, Expression<Func<TTarget, string?>> search) : AdminEntityReference
    where TTarget : class
    where TKey : notnull
{
    private static readonly MethodInfo EfProperty = typeof(EF).GetMethod(nameof(EF.Property))!.MakeGenericMethod(typeof(TKey));

    private static readonly ConstructorInfo Pair = typeof(KeyValuePair<TKey, string?>).GetConstructor([typeof(TKey), typeof(string)])!;

    public override Type TargetType => typeof(TTarget);

    public override IReadOnlySet<string> Reads { get; } = new HashSet<string>(AdminEntityExpressions.ReadKeys(display).Concat(AdminEntityExpressions.ReadKeys(search)), StringComparer.Ordinal);

    public override IReadOnlyList<LambdaExpression> Expressions { get; } = [display, search];

    public override void Check(DbContext context, IEntityType owner, AdminEntityMember member, string name, List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(errors);
        var target = context.Model.FindEntityType(typeof(TTarget));
        if (target is null || target.IsOwned())
        {
            errors.Add($"{name}: Reference<{typeof(TTarget).Name}> needs an entity type of the context; {typeof(TTarget).FullName} is not one.");
            return;
        }

        var property = member.Path is [var only] ? owner.FindProperty(only.Name) : null;
        var foreignKey = property?.GetContainingForeignKeys().FirstOrDefault(fk => fk.Properties.Count == 1 && fk.PrincipalEntityType == target);
        if (foreignKey is null)
        {
            errors.Add($"{name} is not a foreign key of the entity to {typeof(TTarget).Name}. Reference needs a foreign key property with one column (HasForeignKey).");
            return;
        }

        var principal = foreignKey.PrincipalKey.Properties[0];
        if ((Nullable.GetUnderlyingType(principal.ClrType) ?? principal.ClrType) != typeof(TKey))
        {
            errors.Add($"{name}: the key of {typeof(TTarget).Name} has the type {principal.ClrType.Name}, not {typeof(TKey).Name}.");
            return;
        }

        PrincipalKey = principal.Name;
        try
        {
            _ = Search(context, "x", 0, 1).ToQueryString();
            _ = Display(context, []).ToQueryString();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            errors.Add($"{name}: the display or search expression of Reference<{typeof(TTarget).Name}> does not translate to SQL.");
        }
    }

    public override async Task<AdminPickerPage> SearchAsync(DbContext context, string? text, int skip, int take, CancellationToken cancellationToken)
    {
        var rows = await Search(context, text, skip, take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = rows.Take(take).Select(r =>
        {
            var id = AdminEntityValues.Invariant(r.Key) ?? string.Empty;
            return new AdminPickerItem(id, r.Value ?? id);
        }).ToList();
        return new AdminPickerPage(items, rows.Count > take);
    }

    public override async Task<IReadOnlyDictionary<object, string?>> DisplayAsync(DbContext context, IReadOnlyCollection<object> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var typed = keys.OfType<TKey>().Distinct().ToList();
        if (typed.Count == 0)
        {
            return new Dictionary<object, string?>();
        }

        var rows = await Display(context, typed).ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<object, string?>();
        foreach (var (key, value) in rows)
        {
            result[key] = value;
        }

        return result;
    }

    private IQueryable<KeyValuePair<TKey, string?>> Search(DbContext context, string? text, int skip, int take)
    {
        var parameter = Expression.Parameter(typeof(TTarget), "t");
        var rows = Rows(context);
        if (text is not null)
        {
            var pattern = Expression.Field(Expression.Constant(new StrongBox<string>(AdminEntityExpressions.LikePattern(text))), nameof(StrongBox<string>.Value));
            var like = Expression.Call(AdminEntityExpressions.LikeMethod(context), Expression.Property(null, typeof(EF), nameof(EF.Functions)), AdminEntityExpressions.Bind(search, parameter), pattern, Expression.Constant("\\"));
            rows = rows.Where(Expression.Lambda<Func<TTarget, bool>>(like, parameter));
        }

        var key = Expression.Lambda<Func<TTarget, TKey>>(Key(parameter), parameter);
        return rows.OrderBy(display).ThenBy(key).Skip(skip).Take(take).Select(Project(parameter));
    }

    private IQueryable<KeyValuePair<TKey, string?>> Display(DbContext context, List<TKey> keys)
    {
        var parameter = Expression.Parameter(typeof(TTarget), "t");
        var box = Expression.Field(Expression.Constant(new StrongBox<List<TKey>>(keys)), nameof(StrongBox<List<TKey>>.Value));
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(TKey)], box, Key(parameter));
        return Rows(context).Where(Expression.Lambda<Func<TTarget, bool>>(contains, parameter)).Select(Project(parameter));
    }

    /// <summary>The target rows: the base scope of the registered target entity, else the set with the host query filters.</summary>
    private IQueryable<TTarget> Rows(DbContext context) =>
        Target is { } target ? (IQueryable<TTarget>)target.ReadableRows(context) : context.Set<TTarget>().AsNoTracking();

    private MethodCallExpression Key(ParameterExpression parameter) =>
        Expression.Call(EfProperty, parameter, Expression.Constant(PrincipalKey ?? throw new InvalidOperationException("The reference was not checked against the model.")));

    private Expression<Func<TTarget, KeyValuePair<TKey, string?>>> Project(ParameterExpression parameter) =>
        Expression.Lambda<Func<TTarget, KeyValuePair<TKey, string?>>>(Expression.New(Pair, Key(parameter), AdminEntityExpressions.Bind(display, parameter)), parameter);
}
