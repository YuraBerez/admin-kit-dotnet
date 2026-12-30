using System.Linq.Expressions;
using System.Text.RegularExpressions;
using AdminKit.Components;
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
public sealed partial class AdminEntityOptions<TEntity>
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

    /// <summary>The member of <see cref="SoftDelete{TValue}"/>, or null.</summary>
    internal AdminEntityMember? SoftDeleteMember { get; private set; }

    /// <summary>The name of the host query filter that hides the deleted rows, or null.</summary>
    internal string? SoftDeleteFilter { get; private set; }

    internal List<Action<TEntity, AdminEntityValidation>> Validators { get; } = [];

    internal Dictionary<AdminEntityOperations, (AdminBuiltInRoles GrantTo, bool Sensitive)> Permissions { get; } = [];

    /// <summary>The type of <see cref="UseHandler{THandler}"/>, or null for the EF write path.</summary>
    internal Type? HandlerType { get; private set; }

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
        return new AdminEntityColumn<TEntity, TValue>(added, Errors);
    }

    /// <summary>Adds a computed list column. Its value must translate to SQL when the column has a sort, a filter or a search.</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters.</param>
    /// <param name="value">The value expression.</param>
    /// <returns>The column, to set its options.</returns>
    public AdminEntityColumn<TEntity, TValue> Column<TValue>(string key, Expression<Func<TEntity, TValue>> value)
    {
        var added = Member(value, key, Columns, "Column");
        return new AdminEntityColumn<TEntity, TValue>(added, Errors);
    }

    /// <summary>Adds a field of the detail page over a member of the entity or of an owned type. Without fields, the detail page shows the columns.</summary>
    /// <typeparam name="TValue">The member type.</typeparam>
    /// <param name="member">A property access chain on the parameter.</param>
    /// <returns>The field, to set its options.</returns>
    public AdminEntityField<TEntity, TValue> Field<TValue>(Expression<Func<TEntity, TValue>> member)
    {
        var added = Member(member, null, Fields, "Field");
        return new AdminEntityField<TEntity, TValue>(added, Errors);
    }

    /// <summary>Adds a computed, read-only field of the detail page and the form, for example a pair of numbers over a spatial value (<see cref="AdminLatLng"/>).</summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters.</param>
    /// <param name="get">The value expression.</param>
    /// <returns>The field, to set its options.</returns>
    public AdminEntityField<TEntity, TValue> Field<TValue>(string key, Expression<Func<TEntity, TValue>> get)
    {
        var added = Member(get, key, Fields, "Field");
        added.Access = AdminEntityAccess.ReadOnly;
        return new AdminEntityField<TEntity, TValue>(added, Errors);
    }

    /// <summary>
    /// Adds a computed field that the form can write, for example a pair of numbers over a
    /// spatial value: <c>get</c> reads it and <c>set</c> writes it to the entity (host code, so
    /// AdminKit needs no reference to the type of the member).
    /// </summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters.</param>
    /// <param name="get">The value expression.</param>
    /// <param name="set">Writes a value to the entity; it gets null to clear a nullable value.</param>
    /// <returns>The field, to set its options.</returns>
    public AdminEntityField<TEntity, TValue> Field<TValue>(string key, Expression<Func<TEntity, TValue>> get, Action<TEntity, TValue> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var added = Member(get, key, Fields, "Field");
        added.ComputedSetter = (entity, value) => set((TEntity)entity, (TValue)value!);
        added.Access = AdminEntityAccess.Writable;
        return new AdminEntityField<TEntity, TValue>(added, Errors);
    }

    /// <summary>
    /// Deletes a row by setting a member instead of removing it: a delete sets a nullable time
    /// (<see cref="DateTime"/> or <see cref="DateTimeOffset"/>) to the UTC time of now, or a Boolean
    /// to true. The list, the detail page and every write skip a deleted row (a null time or false
    /// is not deleted). The start checks the member type.
    /// </summary>
    /// <typeparam name="TValue"><c>DateTime?</c>, <c>DateTimeOffset?</c> or <c>bool</c>.</typeparam>
    /// <param name="member">A member of the entity, for example <c>p =&gt; p.DeletedAt</c>.</param>
    /// <param name="queryFilterName">The name of the host query filter that also hides the deleted rows (EF Core named filters), or null. The start checks that the model has it.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> SoftDelete<TValue>(Expression<Func<TEntity, TValue>> member, string? queryFilterName = null)
    {
        ArgumentNullException.ThrowIfNull(member);
        var path = AdminEntityExpressions.MemberPath(member);
        if (path is null)
        {
            Errors.Add($"SoftDelete({member}): the expression is not a property access chain on the parameter.");
            return this;
        }

        if (typeof(TValue) != typeof(DateTime?) && typeof(TValue) != typeof(DateTimeOffset?) && typeof(TValue) != typeof(bool))
        {
            Errors.Add($"SoftDelete({member}): the member type is {typeof(TValue).Name}. Use DateTime?, DateTimeOffset? or bool.");
        }

        if (queryFilterName is not null && string.IsNullOrWhiteSpace(queryFilterName))
        {
            Errors.Add("SoftDelete: the query filter name is empty. Use null for no filter.");
        }

        SoftDeleteMember = new AdminEntityMember(AdminEntityExpressions.KeyOf(path), AdminEntityExpressions.Label(path[^1].Name), member, path);
        SoftDeleteFilter = queryFilterName;
        return this;
    }

    /// <summary>
    /// Adds a check of the row after the form values are set on it and before the save, for example
    /// a rule over two fields. Add errors to the validation: the save then stops and the form shows
    /// them. The check must not change the row or call the database.
    /// </summary>
    /// <param name="validate">The check: the row with the new values, and the errors.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> Validate(Action<TEntity, AdminEntityValidation> validate)
    {
        ArgumentNullException.ThrowIfNull(validate);
        Validators.Add(validate);
        return this;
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

    /// <summary>
    /// Writes the entity through a host handler instead of the <c>DbContext</c>: create, update and
    /// delete call <typeparamref name="THandler"/>, which AdminKit registers as a keyed scoped
    /// <see cref="IAdminEntityHandler{TEntity}"/> with the entity key. AdminKit still checks the
    /// field values, the permission and the scope of the row, and audits the write. With a handler, a
    /// member field without a public setter can be written: the handler reads its value from
    /// <see cref="AdminEntityChange{TEntity}.Values"/>, and <c>Create</c> needs no public
    /// parameterless constructor.
    /// </summary>
    /// <typeparam name="THandler">The handler type.</typeparam>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> UseHandler<THandler>()
        where THandler : class, IAdminEntityHandler<TEntity>
    {
        HandlerType = typeof(THandler);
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
    private readonly List<string> _errors;

    internal AdminEntityColumn(AdminEntityMember member, List<string> errors)
    {
        _member = member;
        _errors = errors;
    }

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

    /// <summary>
    /// Shows a value of the column as a status chip (<see cref="AdminStatusChip"/>) with a tone and a label, in the
    /// list and on the detail page (a field with the same key shows the chip too). The CSV export has the label as
    /// plain text. A value without a <c>Chip</c> call shows a chip with the tone of <see cref="ChipDefault"/> and its
    /// usual text; an empty value shows no chip unless it is mapped. A filter of the column is a select of the mapped
    /// values. Each value once.
    /// </summary>
    /// <param name="value">The value, for example <c>OrderStatus.Paid</c> or <c>true</c>; null maps the empty value.</param>
    /// <param name="tone">The tone of the chip.</param>
    /// <param name="label">A strings key or the text of the chip; null for the usual text of the value (the enum name, the option label).</param>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> Chip(TValue value, AdminStatusTone tone, string? label = null)
    {
        var chips = _member.Chips ??= new AdminEntityChips();
        if (!Enum.IsDefined(tone))
        {
            _errors.Add($"Column '{_member.Key}': Chip has the tone {(int)tone}, which is not a defined tone.");
        }

        if (label is not null && string.IsNullOrWhiteSpace(label))
        {
            _errors.Add($"Column '{_member.Key}': Chip has an empty label. Use null for the usual text of the value.");
        }

        if (chips.Map.Any(c => Equals(c.Value, value)))
        {
            _errors.Add($"Column '{_member.Key}': Chip maps the value '{value}' twice.");
            return this;
        }

        chips.Map.Add(new AdminEntityChip(value, tone, label));
        return this;
    }

    /// <summary>
    /// Shows the column as status chips and sets the tone of a value that has no <see cref="Chip"/> call. The default
    /// tone is <see cref="AdminStatusTone.Neutral"/>.
    /// </summary>
    /// <param name="tone">The tone.</param>
    /// <returns>The column.</returns>
    public AdminEntityColumn<TEntity, TValue> ChipDefault(AdminStatusTone tone)
    {
        if (!Enum.IsDefined(tone))
        {
            _errors.Add($"Column '{_member.Key}': ChipDefault has the tone {(int)tone}, which is not a defined tone.");
        }

        (_member.Chips ??= new AdminEntityChips()).DefaultTone = tone;
        return this;
    }
}

/// <summary>A field of the detail page of an entity registration. Every method returns the field.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TValue">The value type.</typeparam>
public sealed class AdminEntityField<TEntity, TValue>
    where TEntity : class
{
    /// <summary>The longest pattern of <see cref="Pattern"/>.</summary>
    private const int MaxPatternLength = 1000;

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    private readonly AdminEntityMember _member;
    private readonly List<string> _errors;

    internal AdminEntityField(AdminEntityMember member, List<string> errors)
    {
        _member = member;
        _errors = errors;
    }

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

    /// <summary>The form needs a value. A property that the EF model makes required (not nullable) needs one without this call.</summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Required()
    {
        _member.RuleRequired = true;
        return this;
    }

    /// <summary>The longest text that the form accepts. Without this call, the EF model limit (<c>HasMaxLength</c>) applies.</summary>
    /// <param name="length">The number of characters, 1 or more.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> MaxLength(int length)
    {
        if (length < 1)
        {
            _errors.Add($"Field '{_member.Key}': MaxLength({length}) must be 1 or more.");
        }

        _member.RuleMaxLength = length;
        return this;
    }

    /// <summary>The smallest and the largest value that the form accepts (a number, a date or a time).</summary>
    /// <param name="min">The smallest value.</param>
    /// <param name="max">The largest value.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Range(TValue min, TValue max)
    {
        if (min is null || max is null || min is not IComparable || Comparer<TValue>.Default.Compare(min, max) > 0)
        {
            _errors.Add($"Field '{_member.Key}': Range needs two comparable values, the first not larger than the second.");
        }

        _member.RuleMin = min;
        _member.RuleMax = max;
        return this;
    }

    /// <summary>A regular expression that the whole text must match, for example <c>^[A-Z]{3}-\d+$</c>. The match has a timeout of one second.</summary>
    /// <param name="pattern">The .NET regular expression.</param>
    /// <param name="message">The error: a strings key or text; null for a general message.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Pattern(string pattern, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            if (pattern.Length is 0 or > MaxPatternLength)
            {
                throw new ArgumentException("empty or too long", nameof(pattern));
            }

            _member.RulePattern = new Regex(@"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant, PatternTimeout);
        }
        catch (ArgumentException)
        {
            _errors.Add($"Field '{_member.Key}': Pattern is not a valid regular expression of 1 to {MaxPatternLength} characters.");
        }

        _member.PatternMessage = message;
        return this;
    }

    /// <summary>
    /// Lets the form write a member that has no public setter, through the handler of
    /// <see cref="AdminEntityOptions{TEntity}.UseHandler{THandler}"/>: the handler reads the value
    /// from <see cref="AdminEntityChange{TEntity}.Values"/>. Without this call such a member is shown
    /// and never written. Only for an entity with a handler and a member field (start check); a
    /// generated key, a generated value and a concurrency token stay read-only.
    /// </summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Editable()
    {
        _member.Editable = true;
        return this;
    }

    /// <summary>Shows a text field as a text area with more lines.</summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Multiline()
    {
        _member.Multiline = true;
        return this;
    }

    /// <summary>
    /// The audit of a change stores the old and the new value of this field. Without this call it
    /// stores only the field key. Not for a sensitive member (start check).
    /// </summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> AuditValues()
    {
        _member.AuditValues = true;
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

    /// <summary>
    /// Shows a foreign key field as a reference to <typeparamref name="TTarget"/>: the form has a
    /// search select (the first 10 matches, case-insensitive contains), and the detail page and a
    /// column with the same key show the display text of the target row instead of the key. The
    /// start checks that the field is a foreign key to <typeparamref name="TTarget"/> in the model of
    /// the context, and that the expressions translate to SQL. The target rows are read through the
    /// same context, with its query filters.
    /// </summary>
    /// <typeparam name="TTarget">The principal entity type of the foreign key, in the same context.</typeparam>
    /// <param name="display">The text of a target row, for example <c>c =&gt; c.Name</c>. Do not show a sensitive value.</param>
    /// <param name="search">The text that the search matches, or null to match <paramref name="display"/>.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Reference<TTarget>(Expression<Func<TTarget, string?>> display, Expression<Func<TTarget, string?>>? search = null)
        where TTarget : class
    {
        ArgumentNullException.ThrowIfNull(display);
        if (_member.IsComputed)
        {
            _errors.Add($"Field '{_member.Key}': Reference needs a foreign key member (p => p.CategoryId), not a computed field.");
            return this;
        }

        _member.Reference = AdminEntityReference.Create<TTarget>(typeof(TValue), display, search ?? display);
        return this;
    }

    /// <summary>
    /// Keeps a foreign key field a plain key. Without this call (and without <c>Reference</c>), a
    /// one-column foreign key to another registered entity of the same context, which has a
    /// <c>Title</c>, shows the title of the target row and has a picker in the form.
    /// </summary>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> NoReference()
    {
        _member.NoReference = true;
        return this;
    }

    /// <summary>
    /// Adds an option and makes the field a select (<see cref="AdminSelect{T}"/>) in the form. Call it once for each
    /// option, in the order to show. The service checks on the server that a written value is one of the options, for
    /// every channel (the form and MCP). A field that can be empty also has a "none" option (see
    /// <see cref="NoneOption"/>). A column with the same key shows the label and has a select filter. For text,
    /// numbers, enums and IDs (start check). Not with <see cref="Options"/>.
    /// </summary>
    /// <param name="value">The value that the field stores; not null.</param>
    /// <param name="label">A strings key or the text that the admin sees.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Option(TValue value, string label)
    {
        var select = _member.Select ??= new AdminEntitySelect();
        if (string.IsNullOrWhiteSpace(label))
        {
            _errors.Add($"Field '{_member.Key}': Option has an empty label.");
        }

        if (select.Source is not null)
        {
            _errors.Add($"Field '{_member.Key}': use Option or Options, not both.");
        }

        if (value is null)
        {
            _errors.Add($"Field '{_member.Key}': Option has a null value. A field that can be empty has a none option without a call; NoneOption(label) sets its label.");
        }
        else if (AdminEntitySelect.Contains(select.Static, value))
        {
            _errors.Add($"Field '{_member.Key}': Option has the value '{value}' twice.");
        }
        else
        {
            select.Static.Add(new AdminEntityChoice(value, label ?? string.Empty));
        }

        return this;
    }

    /// <summary>
    /// Makes the field a select whose options come from <paramref name="source"/>, for example rows of another table.
    /// The source runs in a new service scope each time the form, the list, the detail page, a write check or MCP
    /// <c>describe_entity</c> needs the options, so keep it fast; at most 1,000 options. A null value and a repeated
    /// value are left out. The service checks on the server that a written value is one of the options. Not with
    /// <see cref="Option"/>.
    /// </summary>
    /// <param name="source">Gives the options: the services of the scope and a cancellation token.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> Options(Func<IServiceProvider, CancellationToken, Task<IEnumerable<AdminEntityOption<TValue>>>> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var select = _member.Select ??= new AdminEntitySelect();
        if (select.Source is not null || select.Static.Count > 0)
        {
            _errors.Add($"Field '{_member.Key}': use Option or Options, not both, and Options once.");
            return this;
        }

        select.Source = async (services, cancellationToken) => AdminEntitySelect.FromSource(await source(services, cancellationToken).ConfigureAwait(false));
        return this;
    }

    /// <summary>
    /// Sets the label of the "none" option of a select field that can be empty (a nullable member without
    /// <see cref="Required"/>). The default label is "—". The option sets the value to null.
    /// </summary>
    /// <param name="label">A strings key or the text that the admin sees.</param>
    /// <returns>The field.</returns>
    public AdminEntityField<TEntity, TValue> NoneOption(string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            _errors.Add($"Field '{_member.Key}': NoneOption has an empty label.");
        }

        (_member.Select ??= new AdminEntitySelect()).NoneLabel = label;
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
