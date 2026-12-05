using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Json;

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
    public AdminFilterKind? FilterKind => Filter is { } filter ? filter == AdminFilterKind.Default ? DefaultFilter(Kind) : filter : null;

    public bool ForceJson { get; set; }

    /// <summary>A <see cref="DateTime"/> column of type <c>timestamp without time zone</c>: filter values have the kind Unspecified, not UTC.</summary>
    public bool LocalTimestamp { get; set; }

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

        if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) || t == typeof(decimal) || t == typeof(double) || t == typeof(float))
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

    /// <summary>The body of <paramref name="lambda"/> with its parameter replaced by <paramref name="parameter"/>.</summary>
    public static Expression Bind(LambdaExpression lambda, ParameterExpression parameter) =>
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
