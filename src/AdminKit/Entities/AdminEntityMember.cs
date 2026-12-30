using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Entities;

/// <summary>How the admin shows, filters and parses the value of an entity member.</summary>
internal enum AdminEntityKind
{
    /// <summary>A CLR type that the admin does not support (start error).</summary>
    Unsupported = 0,
    Text,
    Number,
    Boolean,
    Choice,
    DateTime,
    Date,
    Time,
    Id,
    Json,
    LatLng,
}

/// <summary>How the form treats a field.</summary>
internal enum AdminEntityAccess
{
    /// <summary>Shown, never written: no setter, a store-generated value, a concurrency token or a generated key.</summary>
    ReadOnly = 0,

    /// <summary>Written on create only: a key that the database does not generate.</summary>
    CreateOnly,

    /// <summary>Written on create and update.</summary>
    Writable,
}

/// <summary>
/// One registered column, field or child column: a getter expression over the entity (or child)
/// type, with its key, its label and the list options. A member registration has a member chain
/// (<see cref="Path"/>); a computed one has only the getter. The registration copies nothing from
/// the entity at run time: the getter is the allowlist.
/// </summary>
internal sealed class AdminEntityMember
{
    public AdminEntityMember(string key, string label, LambdaExpression getter, IReadOnlyList<MemberInfo>? path)
    {
        Key = key;
        Label = label;
        Getter = getter;
        Path = path;
        ValueType = getter.ReturnType;
        Kind = KindOf(ValueType);
        Access = path is { } p && p[^1] is PropertyInfo { SetMethod.IsPublic: true } ? AdminEntityAccess.Writable : AdminEntityAccess.ReadOnly;
        Attributes = path is { } chain ? [.. chain[^1].GetCustomAttributes<ValidationAttribute>(inherit: true)] : [];
    }

    public string Key { get; }

    public string Label { get; set; }

    /// <summary>The getter: <c>TEntity -&gt; TValue</c>.</summary>
    public LambdaExpression Getter { get; }

    /// <summary>The member chain of a member registration (<c>p =&gt; p.Address.City</c>), or null for a computed one.</summary>
    public IReadOnlyList<MemberInfo>? Path { get; }

    public bool IsComputed => Path is null;

    /// <summary>The CLR type of the value (maybe nullable).</summary>
    public Type ValueType { get; }

    /// <summary>The value type without <see cref="Nullable{T}"/>.</summary>
    public Type Underlying => Nullable.GetUnderlyingType(ValueType) ?? ValueType;

    /// <summary>The kind, from the CLR type; a string column mapped to <c>json</c> or <c>jsonb</c> becomes <see cref="AdminEntityKind.Json"/> at the start check.</summary>
    public AdminEntityKind Kind { get; set; }

    /// <summary><c>.Sensitive()</c> on this registration.</summary>
    public bool MarkedSensitive { get; set; }

    /// <summary>The effective sensitivity of the member key (any registration, <c>e.Sensitive</c>, or a computed getter that reads a sensitive member).</summary>
    public bool Sensitive { get; set; }

    public bool Searchable { get; set; }

    public bool Sortable { get; set; }

    public bool DefaultSort { get; set; }

    public bool DefaultDescending { get; set; }

    /// <summary>The filter kind as registered; null when the column has no filter.</summary>
    public AdminFilterKind? Filter { get; set; }

    /// <summary>The filter kind in use: <see cref="AdminFilterKind.Default"/> resolved for the kind.</summary>
    public AdminFilterKind? FilterKind => Filter is { } filter ? filter == AdminFilterKind.Default ? (HasChoices ? AdminFilterKind.Exact : DefaultFilter(Kind)) : filter : null;

    /// <summary>The options of a select field (<c>.Option</c>, <c>.Options</c>), or null. A column shares the options of the field with its key.</summary>
    public AdminEntitySelect? Select { get; set; }

    /// <summary>The status chips of a column (<c>.Chip</c>, <c>.ChipDefault</c>), or null. A field shares the chips of the column with its key.</summary>
    public AdminEntityChips? Chips { get; set; }

    /// <summary>True when the value is one of a fixed set: the filter is a select and its default kind is exact.</summary>
    public bool HasChoices => Select is not null || Chips is { Map.Count: > 0 };

    public bool ForceJson { get; set; }

    /// <summary>A <see cref="DateTime"/> column of type <c>timestamp without time zone</c>: filter values have the kind Unspecified, not UTC.</summary>
    public bool LocalTimestamp { get; set; }

    /// <summary>
    /// How the form treats the field: from the setter of the member (a computed field: its
    /// <c>set</c>), and at the model check from the EF property (keys, generated values, tokens).
    /// </summary>
    public AdminEntityAccess Access { get; set; }

    /// <summary>The setter of a computed field (<c>Field(key, get, set)</c>): entity, value.</summary>
    public Action<object, object?>? ComputedSetter { get; set; }

    /// <summary>True when <see cref="Write"/> can set the value: a computed setter, or a member with a public setter.</summary>
    public bool CanSet => ComputedSetter is not null || (Path is { } p && p[^1] is PropertyInfo { SetMethod.IsPublic: true });

    /// <summary>The target of a foreign key field (<c>.Reference&lt;TTarget&gt;(display, search)</c>), or null. A column shares the reference of the field with its key.</summary>
    public AdminEntityReference? Reference { get; set; }

    /// <summary><c>.NoReference()</c>: the member stays a plain key, also when it is a foreign key to a registered entity.</summary>
    public bool NoReference { get; set; }

    /// <summary>The DataAnnotations of the member property (none for a computed field).</summary>
    public IReadOnlyList<ValidationAttribute> Attributes { get; }

    /// <summary><c>.Required()</c>: a value is required.</summary>
    public bool RuleRequired { get; set; }

    /// <summary><c>.MaxLength(n)</c>.</summary>
    public int? RuleMaxLength { get; set; }

    /// <summary><c>.Range(min, max)</c>: the limits as values of the type without nullable.</summary>
    public object? RuleMin { get; set; }

    /// <summary><c>.Range(min, max)</c>.</summary>
    public object? RuleMax { get; set; }

    /// <summary><c>.Pattern(regex)</c>: the whole text must match.</summary>
    public Regex? RulePattern { get; set; }

    /// <summary>The message of <see cref="RulePattern"/>, or null for the default message.</summary>
    public string? PatternMessage { get; set; }

    /// <summary><c>.Editable()</c>: with a handler, a member without a public setter is written through the handler.</summary>
    public bool Editable { get; set; }

    /// <summary><c>.Multiline()</c>: a text area on the form.</summary>
    public bool Multiline { get; set; }

    /// <summary><c>.AuditValues()</c>: the audit stores the old and new value, not only the key.</summary>
    public bool AuditValues { get; set; }

    /// <summary>From the EF model: the property is not nullable.</summary>
    public bool ModelRequired { get; set; }

    /// <summary>From the EF model: <c>HasMaxLength</c>.</summary>
    public int? ModelMaxLength { get; set; }

    /// <summary>From the EF model: <c>HasPrecision</c> (all digits).</summary>
    public int? ModelPrecision { get; set; }

    /// <summary>From the EF model: <c>HasPrecision</c> (digits after the point).</summary>
    public int? ModelScale { get; set; }

    /// <summary>True when the form can write the field on create (<paramref name="create"/>) or on update.</summary>
    public bool CanWrite(bool create) => Access == AdminEntityAccess.Writable || (create && Access == AdminEntityAccess.CreateOnly);

    /// <summary>A value is required: a rule, a non-nullable EF property, or a value type without nullable.</summary>
    public bool IsRequired => RuleRequired || ModelRequired || (ValueType.IsValueType && Nullable.GetUnderlyingType(ValueType) is null);

    /// <summary>The longest text: the rule, else the EF model, else none.</summary>
    public int? MaxLength => RuleMaxLength ?? ModelMaxLength;

    /// <summary>Reads the value from an entity in memory (a member chain gives null when a part is null).</summary>
    public object? Read(object entity) => (_read ??= AdminEntityExpressions.CompileReader(this))(entity);

    /// <summary>Sets the value on an entity in memory: the member chain (a missing owned object is created) or the computed setter.</summary>
    public void Write(object entity, object? value)
    {
        if (ComputedSetter is { } computed)
        {
            computed(entity, value);
            return;
        }

        (_write ??= AdminEntityExpressions.CompileWriter(this))(entity, value);
    }

    private Func<object, object?>? _read;
    private Action<object, object?>? _write;

    /// <summary>The keys of the members that the getter reads (member chains on the parameter, in snake case).</summary>
    public IReadOnlySet<string> Reads => _reads ??= AdminEntityExpressions.ReadKeys(Getter);

    private IReadOnlySet<string>? _reads;

    public static AdminFilterKind DefaultFilter(AdminEntityKind kind) => kind switch
    {
        AdminEntityKind.Text => AdminFilterKind.Contains,
        AdminEntityKind.DateTime or AdminEntityKind.Date or AdminEntityKind.Time => AdminFilterKind.Range,
        _ => AdminFilterKind.Exact,
    };

    /// <summary>True when the filter kind fits the kind of the value.</summary>
    public static bool Fits(AdminEntityKind kind, AdminFilterKind filter) => (kind, filter) switch
    {
        (AdminEntityKind.Text, AdminFilterKind.Contains or AdminFilterKind.Exact) => true,
        (AdminEntityKind.Number, AdminFilterKind.Exact or AdminFilterKind.Range) => true,
        (AdminEntityKind.DateTime or AdminEntityKind.Date or AdminEntityKind.Time, AdminFilterKind.Range) => true,
        (AdminEntityKind.Boolean or AdminEntityKind.Choice or AdminEntityKind.Id, AdminFilterKind.Exact) => true,
        _ => false,
    };

    public static AdminEntityKind KindOf(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        if (t == typeof(string))
        {
            return AdminEntityKind.Text;
        }

        if (t.IsEnum)
        {
            return AdminEntityKind.Choice;
        }

        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(uint) || t == typeof(ulong) || t == typeof(decimal) || t == typeof(double) || t == typeof(float))
        {
            return AdminEntityKind.Number;
        }

        if (t == typeof(bool))
        {
            return AdminEntityKind.Boolean;
        }

        if (t == typeof(DateTime) || t == typeof(DateTimeOffset))
        {
            return AdminEntityKind.DateTime;
        }

        if (t == typeof(DateOnly))
        {
            return AdminEntityKind.Date;
        }

        if (t == typeof(TimeOnly))
        {
            return AdminEntityKind.Time;
        }

        if (t == typeof(Guid))
        {
            return AdminEntityKind.Id;
        }

        if (t == typeof(JsonDocument) || t == typeof(JsonElement))
        {
            return AdminEntityKind.Json;
        }

        return t == typeof(AdminLatLng) ? AdminEntityKind.LatLng : AdminEntityKind.Unsupported;
    }
}

/// <summary>Compares members by module and metadata token, so a property from a base type and from a derived type is the same.</summary>
internal sealed class AdminMemberComparer : IEqualityComparer<MemberInfo>
{
    public static readonly AdminMemberComparer Instance = new();

    public bool Equals(MemberInfo? x, MemberInfo? y) =>
        ReferenceEquals(x, y) || (x is not null && y is not null && x.MetadataToken == y.MetadataToken && x.Module == y.Module);

    public int GetHashCode(MemberInfo obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return HashCode.Combine(obj.MetadataToken, obj.Module);
    }
}

/// <summary>Expression helpers of the entity registration and the query pipeline.</summary>
internal static class AdminEntityExpressions
{
    /// <summary>
    /// The member chain of <c>p =&gt; p.A.B</c> (properties only), or null when the body is not a
    /// chain of property accesses on the parameter. A conversion around the body (a value type to
    /// <c>object</c>) is not allowed: the getter type is the member type.
    /// </summary>
    public static IReadOnlyList<MemberInfo>? MemberPath(LambdaExpression lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        var path = new List<MemberInfo>();
        var node = lambda.Body;
        while (node is MemberExpression { Member: PropertyInfo } member)
        {
            path.Insert(0, member.Member);
            node = member.Expression;
        }

        return path.Count > 0 && node == lambda.Parameters[0] ? path : null;
    }

    /// <summary>The key of a member chain: the property names in snake case, joined with <c>_</c>.</summary>
    public static string KeyOf(IEnumerable<MemberInfo> path) => string.Join('_', path.Select(m => SnakeCase(m.Name)));

    /// <summary>The default label of a member or key: its words in sentence case (<c>UpdatedAt</c> and <c>updated_at</c> give "Updated at").</summary>
    public static string Label(string name)
    {
        var words = SnakeCase(name).Replace('_', ' ').Trim();
        return words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static string SnakeCase(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                // A new word: after a lower-case letter or a digit, or before a lower-case letter in an acronym (HTMLText -> html_text).
                if (i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
                {
                    text.Append('_');
                }

                text.Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    /// <summary>The keys of every property chain on the parameter that the lambda reads (for the sensitivity rule of computed members and the title).</summary>
    public static IReadOnlySet<string> ReadKeys(LambdaExpression lambda)
    {
        var finder = new ChainFinder(lambda.Parameters[0]);
        finder.Visit(lambda.Body);
        return finder.Keys;
    }

    /// <summary>
    /// A reader of the member on an entity in memory. A member chain is null-safe (a missing owned
    /// object gives null); a computed getter runs as the host wrote it.
    /// </summary>
    public static Func<object, object?> CompileReader(AdminEntityMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var entity = Expression.Parameter(typeof(object), "entity");
        var typed = Expression.Convert(entity, member.Getter.Parameters[0].Type);
        Expression body;
        if (member.Path is { } path)
        {
            // Each object on the way is checked: a == null ? null : a.B == null ? null : a.B.C.
            Expression current = typed;
            var checks = new List<Expression>();
            foreach (var property in path.Cast<PropertyInfo>())
            {
                if (!current.Type.IsValueType)
                {
                    checks.Add(current);
                }

                current = Expression.Property(current, property);
            }

            body = Expression.Convert(current, typeof(object));
            for (var i = checks.Count - 1; i >= 1; i--)
            {
                body = Expression.Condition(Expression.Equal(checks[i], Expression.Constant(null, checks[i].Type)), Expression.Constant(null, typeof(object)), body);
            }
        }
        else
        {
            body = Expression.Convert(Bind(member.Getter, typed), typeof(object));
        }

        return Expression.Lambda<Func<object, object?>>(body, entity).Compile();
    }

    /// <summary>
    /// A writer of a member chain on an entity in memory: <c>p.A.B = value</c>. A missing owned
    /// object on the way is created with its public parameterless constructor.
    /// </summary>
    /// <exception cref="InvalidOperationException">The member has no member chain or no public setter.</exception>
    public static Action<object, object?> CompileWriter(AdminEntityMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member.Path is not { } path || path[^1] is not PropertyInfo { SetMethod.IsPublic: true } last)
        {
            throw new InvalidOperationException($"The member '{member.Key}' has no public setter.");
        }

        var entity = Expression.Parameter(typeof(object), "entity");
        var value = Expression.Parameter(typeof(object), "value");
        var locals = new List<ParameterExpression>();
        var steps = new List<Expression>();
        Expression current = Expression.Convert(entity, member.Getter.Parameters[0].Type);
        foreach (var property in path.Take(path.Count - 1).Cast<PropertyInfo>())
        {
            var local = Expression.Variable(property.PropertyType, property.Name);
            locals.Add(local);
            steps.Add(Expression.Assign(local, Expression.Property(current, property)));
            if (!property.PropertyType.IsValueType && property.SetMethod is { IsPublic: true } && property.PropertyType.GetConstructor(Type.EmptyTypes) is not null)
            {
                steps.Add(Expression.IfThen(
                    Expression.Equal(local, Expression.Constant(null, property.PropertyType)),
                    Expression.Block(Expression.Assign(local, Expression.New(property.PropertyType)), Expression.Assign(Expression.Property(current, property), local))));
            }

            current = local;
        }

        steps.Add(Expression.Assign(Expression.Property(current, last), Expression.Convert(value, last.PropertyType)));
        return Expression.Lambda<Action<object, object?>>(Expression.Block(locals, steps), entity, value).Compile();
    }

    /// <summary>
    /// A <c>LIKE</c> pattern for "contains <paramref name="text"/>": <c>\</c>, <c>%</c>, <c>_</c> and <c>[</c>
    /// are escaped with <c>\</c> (the query gives <c>ESCAPE '\'</c>). SQL Server reads <c>[...]</c> as a
    /// character class; <c>\[</c> is a literal <c>[</c> on every provider.
    /// </summary>
    public static string LikePattern(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal) + "%";
    }

    /// <summary>
    /// The "contains" function for a host context: <c>ILIKE</c> on PostgreSQL (found at run time in the
    /// loaded Npgsql provider, so the core has no reference to it), else <c>LIKE</c>. <c>LIKE</c> is
    /// case-insensitive on SQL Server with the usual <c>_CI_</c> collation and on SQLite for ASCII.
    /// </summary>
    public static MethodInfo LikeMethod(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.Equals(context.Database.ProviderName, NpgsqlProvider, StringComparison.Ordinal) && NpgsqlILike.Value is { } ilike ? ilike : Like;
    }

    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    private static readonly Type[] LikeParameters = [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)];

    private static readonly MethodInfo Like = typeof(DbFunctionsExtensions).GetMethod(nameof(DbFunctionsExtensions.Like), LikeParameters)!;

    private static readonly Lazy<MethodInfo?> NpgsqlILike = new(() =>
        Type.GetType("Microsoft.EntityFrameworkCore.NpgsqlDbFunctionsExtensions, Npgsql.EntityFrameworkCore.PostgreSQL", throwOnError: false)
            ?.GetMethod("ILike", LikeParameters));

    /// <summary>The body of <paramref name="lambda"/> with its parameter replaced by <paramref name="parameter"/> (a parameter or any expression of its type).</summary>
    public static Expression Bind(LambdaExpression lambda, Expression parameter) =>
        new Replacer(lambda.Parameters[0], parameter).Visit(lambda.Body);

    private sealed class Replacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    private sealed class ChainFinder(ParameterExpression parameter) : ExpressionVisitor
    {
        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitMember(MemberExpression node)
        {
            // The longest chain on the parameter; every prefix of it is read too (p.Address.City reads address and address_city).
            var path = new List<MemberInfo>();
            Expression? current = node;
            while (current is MemberExpression member)
            {
                path.Insert(0, member.Member);
                current = member.Expression;
            }

            if (current == parameter)
            {
                for (var i = 1; i <= path.Count; i++)
                {
                    Keys.Add(KeyOf(path.Take(i)));
                }

                return node;
            }

            return base.VisitMember(node);
        }
    }
}
