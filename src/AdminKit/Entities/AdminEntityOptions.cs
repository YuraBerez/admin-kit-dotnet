using System.Linq.Expressions;
using AdminKit.Entities;

namespace AdminKit;

/// <summary>How the list of an entity counts its rows.</summary>
public enum AdminEntityCount
{
    /// <summary>The list runs a count with the same filters and shows "page n of m". The default.</summary>
    Exact = 0,

    /// <summary>No count: the list reads one row more than the page to know if there is a next page. Use it for a large table.</summary>
    None = 1,
}

/// <summary>
/// The registration of one host entity, set in
/// <see cref="AdminKitBuilder.AddEntity{TContext, TEntity}(string, Action{AdminEntityOptions{TEntity}})"/>.
/// The registered columns and fields are an allowlist: the admin never reads another member of the
/// entity. The rules are checked when the host starts.
/// </summary>
/// <typeparam name="TEntity">The entity type of the host <c>DbContext</c>.</typeparam>
public sealed class AdminEntityOptions<TEntity>
    where TEntity : class
{
    internal AdminEntityOptions()
    {
    }

    /// <summary>A strings key or the text of the plural name in the menu and the list title, for example "Products". Required.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The ID of a registered menu group for the menu link; null (default) puts it in the group Data.</summary>
    public string? MenuGroup { get; set; }

    /// <summary>The menu icon (SVG markup or path data), or null for the default icon.</summary>
    public string? Icon { get; set; }

    /// <summary>The position of the menu link in its group.</summary>
    public int Order { get; set; }

    /// <summary>The operations that the admin offers. The default is <see cref="AdminEntityOperations.Read"/> only; <see cref="AdminEntityOperations.Read"/> is always required.</summary>
    public AdminEntityOperations Operations { get; set; } = AdminEntityOperations.Read;

    /// <summary>How the list counts its rows. The default is <see cref="AdminEntityCount.Exact"/>.</summary>
    public AdminEntityCount Count { get; set; } = AdminEntityCount.Exact;

    /// <summary>The timeout of one database call: 1 second to 5 minutes. The default is 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    internal Type? Strings { get; private set; }

    internal LambdaExpression? TitleExpression { get; private set; }

    internal Func<IQueryable<TEntity>, IQueryable<TEntity>>? Scope { get; private set; }

    internal List<AdminEntityMember> Columns { get; } = [];

    internal List<AdminEntityMember> Fields { get; } = [];

    internal List<AdminEntityChildSet> ChildSets { get; } = [];

    internal HashSet<string> SensitiveKeys { get; } = new(StringComparer.Ordinal);

    internal Dictionary<AdminEntityOperations, (AdminBuiltInRoles GrantTo, bool Sensitive)> Permissions { get; } = [];

    /// <summary>Errors of the calls (for example an expression that is not a member access); the start reports them.</summary>
    internal List<string> Errors { get; } = [];

    /// <summary>Shows the display name, the labels and the enum names through these resources.</summary>
    /// <typeparam name="TResources">The marker type of a <c>.resx</c> file.</typeparam>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> UseStrings<TResources>()
    {
        Strings = typeof(TResources);
        return this;
    }

    /// <summary>The title of a row in the detail header, for example <c>p =&gt; p.Name</c>. It must not read a sensitive member.</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="title">The title expression.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Title<TValue>(Expression<Func<TEntity, TValue>> title)
    {
        ArgumentNullException.ThrowIfNull(title);
        TitleExpression = title;
        return this;
    }

    /// <summary>
    /// The base scope of every read, for example <c>q =&gt; q.Where(p =&gt; p.Kind != Kind.Internal)</c>.
    /// The host query filters also stay on. A row outside the scope is not found.
    /// </summary>
    /// <param name="scope">Returns the scoped query; it must translate to SQL.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Query(Func<IQueryable<TEntity>, IQueryable<TEntity>> scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Scope = scope;
        return this;
    }

    /// <summary>Adds a list column over a member of the entity or of an owned type, for example <c>p =&gt; p.Name</c> or <c>p =&gt; p.Address.City</c>. The key is the member path in snake case.</summary>
    /// <typeparam name="TValue">The member type.</typeparam>
    /// <param name="member">A property access chain on the parameter.</param>
    /// <returns>The column, to set its options.</returns>
    public AdminEntityColumn<TEntity, TValue> Column<TValue>(Expression<Func<TEntity, TValue>> member)
    {
        var added = Member(member, null, Columns, "Column");
        return new AdminEntityColumn<TEntity, TValue>(added);
    }

    /// <summary>Adds a computed list column. Its value must translate to SQL when the column has a sort, a filter or a search.</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters.</param>
    /// <param name="value">The value expression.</param>
    /// <returns>The column, to set its options.</returns>
    public AdminEntityColumn<TEntity, TValue> Column<TValue>(string key, Expression<Func<TEntity, TValue>> value)
    {
        var added = Member(value, key, Columns, "Column");
        return new AdminEntityColumn<TEntity, TValue>(added);
    }

    /// <summary>Adds a field of the detail page over a member of the entity or of an owned type. Without fields, the detail page shows the columns.</summary>
    /// <typeparam name="TValue">The member type.</typeparam>
    /// <param name="member">A property access chain on the parameter.</param>
    /// <returns>The field, to set its options.</returns>
    public AdminEntityField<TEntity, TValue> Field<TValue>(Expression<Func<TEntity, TValue>> member)
    {
        var added = Member(member, null, Fields, "Field");
        return new AdminEntityField<TEntity, TValue>(added);
    }

    /// <summary>Adds a computed, read-only field of the detail page, for example a pair of numbers over a spatial value (<see cref="AdminLatLng"/>).</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters.</param>
    /// <param name="get">The value expression.</param>
    /// <returns>The field, to set its options.</returns>
    public AdminEntityField<TEntity, TValue> Field<TValue>(string key, Expression<Func<TEntity, TValue>> get)
    {
        var added = Member(get, key, Fields, "Field");
        return new AdminEntityField<TEntity, TValue>(added);
    }

    /// <summary>
    /// Marks a member as sensitive for every use: the list shows <c>***</c>, the detail page shows the
    /// value only to an admin with the update permission, and the member cannot have a search, a
    /// filter or a sort (start check).
    /// </summary>
    /// <typeparam name="TValue">The member type.</typeparam>
    /// <param name="member">A property access chain on the parameter.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Sensitive<TValue>(Expression<Func<TEntity, TValue>> member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (AdminEntityExpressions.MemberPath(member) is { } path)
        {
            SensitiveKeys.Add(AdminEntityExpressions.KeyOf(path));
        }
        else
        {
            Errors.Add($"Sensitive({member}): the expression is not a property access chain on the parameter.");
        }

        return this;
    }

    /// <summary>Shows a child collection as a read-only table on the detail page (at most 200 rows).</summary>
    /// <typeparam name="TChild">The child entity type.</typeparam>
    /// <param name="items">The collection navigation, for example <c>p =&gt; p.Variants</c>.</param>
    /// <param name="configure">Adds the columns of the table.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Children<TChild>(Expression<Func<TEntity, IEnumerable<TChild>>> items, Action<AdminEntityChildren<TEntity, TChild>> configure)
        where TChild : class
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(configure);
        var path = AdminEntityExpressions.MemberPath(items);
        if (path is not { Count: 1 })
        {
            Errors.Add($"Children({items}): the expression is not a collection navigation of the entity (p => p.Items).");
            return this;
        }

        var set = new AdminEntityChildSet<TEntity, TChild>(AdminEntityExpressions.KeyOf(path), path[0].Name, items);
        configure(new AdminEntityChildren<TEntity, TChild>(set, Errors));
        ChildSets.Add(set);
        return this;
    }

    /// <summary>Changes the default roles and the sensitivity of the permission of one operation.</summary>
    /// <param name="operation">Exactly one operation.</param>
    /// <param name="grantTo">The built-in roles that get the permission.</param>
    /// <param name="sensitive">True when the permission needs a session with two-factor sign-in.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Permission(AdminEntityOperations operation, AdminBuiltInRoles grantTo, bool sensitive = false)
    {
        Permissions[operation] = (grantTo, sensitive);
        return this;
    }

    internal AdminEntityMember Member(LambdaExpression expression, string? key, List<AdminEntityMember> list, string call)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var path = key is null ? AdminEntityExpressions.MemberPath(expression) : null;
        if (key is null && path is null)
        {
            Errors.Add($"{call}({expression}): the expression is not a property access chain on the parameter. Use {call}(key, expression) for a computed value.");
        }

        var memberKey = key ?? (path is null ? string.Empty : AdminEntityExpressions.KeyOf(path));
        var label = AdminEntityExpressions.Label(path is null ? memberKey : path[^1].Name);
        var member = new AdminEntityMember(memberKey, label, expression, path);
        list.Add(member);
        return member;
    }
}

/// <summary>A list column of an entity registration. Every method returns the column.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class AdminEntityColumn<TEntity, TValue>
    where TEntity : class
{
    private readonly AdminEntityMember _member;

    internal AdminEntityColumn(AdminEntityMember member) => _member = member;

    /// <summary>The key of the column (the member path in snake case, or the key of a computed column).</summary>
    public string Key => _member.Key;

    /// <summary>Sets the header: a strings key or text. The default is the member name in sentence case ("Updated at").</summary>
    /// <param name="label">The label.</param>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Label(string label)
    {
        _member.Label = label;
        return this;
    }

    /// <summary>Includes the column in the search box (case-insensitive contains). Text columns only.</summary>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Search()
    {
        _member.Searchable = true;
        return this;
    }

    /// <summary>Lets the admin sort the list by the column.</summary>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Sort()
    {
        _member.Sortable = true;
        return this;
    }

    /// <summary>Sorts the list by this column when the admin chose no sort. Implies <see cref="Sort"/>. One column at most.</summary>
    /// <param name="descending">True for the largest value first.</param>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> DefaultSort(bool descending = false)
    {
        _member.Sortable = true;
        _member.DefaultSort = true;
        _member.DefaultDescending = descending;
        return this;
    }

    /// <summary>Adds a filter above the list.</summary>
    /// <param name="kind">The filter kind; the default fits the kind of the column.</param>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Filter(AdminFilterKind kind = AdminFilterKind.Default)
    {
        _member.Filter = kind;
        return this;
    }

    /// <summary>Marks the member as sensitive for every use (see <see cref="AdminEntityOptions{TEntity}.Sensitive{TValue}"/>).</summary>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Sensitive()
    {
        _member.MarkedSensitive = true;
        return this;
    }

    /// <summary>Shows a string value as JSON (a column mapped to <c>json</c> or <c>jsonb</c> is JSON without this call).</summary>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Json()
    {
        _member.ForceJson = true;
        return this;
    }
}

/// <summary>A field of the detail page of an entity registration. Every method returns the field.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class AdminEntityField<TEntity, TValue>
    where TEntity : class
{
    private readonly AdminEntityMember _member;

    internal AdminEntityField(AdminEntityMember member) => _member = member;

    /// <summary>The key of the field (the member path in snake case, or the key of a computed field).</summary>
    public string Key => _member.Key;

    /// <summary>Sets the label: a strings key or text. The default is the member name in sentence case ("Updated at").</summary>
    /// <param name="label">The label.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Label(string label)
    {
        _member.Label = label;
        return this;
    }

    /// <summary>Marks the member as sensitive for every use (see <see cref="AdminEntityOptions{TEntity}.Sensitive{TValue}"/>).</summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Sensitive()
    {
        _member.MarkedSensitive = true;
        return this;
    }

    /// <summary>Shows a string value as JSON (a column mapped to <c>json</c> or <c>jsonb</c> is JSON without this call).</summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Json()
    {
        _member.ForceJson = true;
        return this;
    }
}

/// <summary>The read-only table of a child collection on the detail page.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TChild">The child entity type.</typeparam>
public sealed class AdminEntityChildren<TEntity, TChild>
    where TEntity : class
    where TChild : class
{
    private readonly AdminEntityChildSet _set;
    private readonly List<string> _errors;

    internal AdminEntityChildren(AdminEntityChildSet set, List<string> errors)
    {
        _set = set;
        _errors = errors;
    }

    /// <summary>The title of the table: a strings key or text. The default is the navigation name.</summary>
    public string Label
    {
        get => _set.Label;
        set => _set.Label = value;
    }

    /// <summary>Adds a column over a member of the child type.</summary>
    /// <typeparam name="TValue">The member type.</typeparam>
    /// <param name="member">A property access chain on the parameter.</param>
    /// <param name="label">The header: a strings key or text; the default is the member name in sentence case.</param>
    /// <returns>This table.</returns>
    public AdminEntityChildren<TEntity, TChild> Column<TValue>(Expression<Func<TChild, TValue>> member, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(member);
        var path = AdminEntityExpressions.MemberPath(member);
        if (path is null)
        {
            _errors.Add($"Children '{_set.Key}': Column({member}) is not a property access chain on the parameter.");
            return this;
        }

        _set.Columns.Add(new AdminEntityMember(AdminEntityExpressions.KeyOf(path), label ?? AdminEntityExpressions.Label(path[^1].Name), member, path));
        return this;
    }
}
