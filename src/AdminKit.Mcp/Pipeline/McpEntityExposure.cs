using System.Collections.Frozen;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdminKit.Entities;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// What the MCP read tools may show of one entity (ADR-0024, amendment "entity read tools"): the column and field
/// keys whose getter crosses into another entity or into host code, the title, the search, the default sort, the
/// references whose display text is hidden, and the child tables. Only strings, flags and entities, so the tool code
/// can use it.
/// </summary>
internal sealed class McpEntityView(
    AdminEntity entity,
    IReadOnlySet<string> crossingKeys,
    bool titleCrosses,
    IReadOnlySet<AdminEntityReference> hiddenReferences,
    IReadOnlyList<McpChildView> children,
    McpWriteView? writes = null)
{
    public AdminEntity Entity { get; } = entity;

    /// <summary>What the MCP write tools may write (ADR-0024, amendment "entity write tools").</summary>
    public McpWriteView Writes { get; } = writes ?? McpWriteView.None;

    /// <summary>The column and field keys whose values are always <c>***</c> over MCP (also on a reveal).</summary>
    public IReadOnlySet<string> CrossingKeys { get; } = crossingKeys;

    /// <summary>True when the title is null over MCP.</summary>
    public bool TitleCrosses { get; } = titleCrosses;

    /// <summary>True when a searchable column crosses: a search is refused.</summary>
    public bool SearchRefused { get; } = entity.Columns.Any(c => c.Searchable && crossingKeys.Contains(c.Key));

    /// <summary>True when the default sort column crosses: a search without <c>sort_by</c> is in key order.</summary>
    public bool DefaultSortCrosses { get; } = entity.Columns.FirstOrDefault(c => c.DefaultSort) is { } sort && crossingKeys.Contains(sort.Key);

    /// <summary>The member keys whose reference shows no display text over MCP (<c>hidden: true</c>).</summary>
    public IReadOnlySet<string> HiddenReferenceKeys { get; } = entity.Columns.Concat(entity.Fields)
        .Where(m => m.Reference is { } r && hiddenReferences.Contains(r)).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>The references whose display text is hidden over MCP.</summary>
    public IReadOnlySet<AdminEntityReference> HiddenReferences { get; } = hiddenReferences;

    /// <summary>The child tables, in the order of the entity.</summary>
    public IReadOnlyList<McpChildView> Children { get; } = children;

    /// <summary>True when the key is sensitive on the entity and does not cross: a reveal can show it.</summary>
    public bool Revealable(AdminEntityMember member) => member.Sensitive && !CrossingKeys.Contains(member.Key);

    /// <summary>The child table with the key, or null.</summary>
    public McpChildView? Child(string key) => Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));
}

/// <summary>One child table over MCP.</summary>
/// <param name="Key">The key of the child table.</param>
/// <param name="StaticallyOmitted">True when the child type has no registration, or one of its registrations is excluded.</param>
/// <param name="Registrations">The registered entities of the child type (its base and derived types too); the admin needs the read permission of each.</param>
/// <param name="MaskedColumns">The child column keys that are always <c>***</c>.</param>
internal sealed record McpChildView(string Key, bool StaticallyOmitted, IReadOnlyList<AdminEntity> Registrations, IReadOnlySet<string> MaskedColumns);

/// <summary>
/// Finds, once at start, the members whose values the MCP read tools must not show (ADR-0024, amendment "entity read
/// tools", an extension of E9 for MCP). It walks the getter of every column, field, title, reference display and search,
/// and child column. A member crosses when its getter reaches an excluded entity, a sensitive member of a registered
/// entity (the union over every registration of a CLR type, its base and derived types too), host code (a method,
/// constructor, operator or conversion of a host type with a value that is not a simple value, a virtual member of a
/// host object such as <c>ToString</c>, a host object given to framework code), a host property that EF does not map
/// and that is not an auto-property, or an expression node that is not on the allowlist. It needs no database.
/// </summary>
internal sealed partial class McpEntityExposure
{
    /// <summary>The expression nodes that the walk knows. Any other node crosses (fail closed).</summary>
    internal static readonly FrozenSet<ExpressionType> KnownNodes = new[]
    {
        ExpressionType.Add, ExpressionType.AddChecked, ExpressionType.And, ExpressionType.AndAlso, ExpressionType.ArrayLength,
        ExpressionType.ArrayIndex, ExpressionType.Call, ExpressionType.Coalesce, ExpressionType.Conditional, ExpressionType.Constant,
        ExpressionType.Convert, ExpressionType.ConvertChecked, ExpressionType.Divide, ExpressionType.Equal, ExpressionType.ExclusiveOr,
        ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual, ExpressionType.Lambda, ExpressionType.LeftShift,
        ExpressionType.LessThan, ExpressionType.LessThanOrEqual, ExpressionType.MemberAccess, ExpressionType.Modulo,
        ExpressionType.Multiply, ExpressionType.MultiplyChecked, ExpressionType.Negate, ExpressionType.NegateChecked,
        ExpressionType.UnaryPlus, ExpressionType.New, ExpressionType.NewArrayInit, ExpressionType.Not, ExpressionType.NotEqual,
        ExpressionType.Or, ExpressionType.OrElse, ExpressionType.Parameter, ExpressionType.Quote, ExpressionType.RightShift,
        ExpressionType.Subtract, ExpressionType.SubtractChecked, ExpressionType.TypeAs, ExpressionType.TypeIs, ExpressionType.TypeEqual,
        ExpressionType.Default, ExpressionType.Power, ExpressionType.OnesComplement,
    }.ToFrozenSet();

    /// <summary>
    /// The <see cref="Enumerable"/> methods that call no member of an element, so an element of a host type can pass
    /// (its members are walked in the lambdas). The ordering and the min and max methods also need a key that is not a
    /// host type.
    /// </summary>
    internal static readonly FrozenSet<string> SafeLinq = new[]
    {
        nameof(Enumerable.Where), nameof(Enumerable.Select), nameof(Enumerable.SelectMany), nameof(Enumerable.First),
        nameof(Enumerable.FirstOrDefault), nameof(Enumerable.Last), nameof(Enumerable.LastOrDefault), nameof(Enumerable.Single),
        nameof(Enumerable.SingleOrDefault), nameof(Enumerable.ElementAt), nameof(Enumerable.ElementAtOrDefault),
        nameof(Enumerable.Count), nameof(Enumerable.LongCount), nameof(Enumerable.Any), nameof(Enumerable.All), nameof(Enumerable.Sum),
        nameof(Enumerable.Average), nameof(Enumerable.Min), nameof(Enumerable.Max), nameof(Enumerable.Take), nameof(Enumerable.Skip),
        nameof(Enumerable.OrderBy), nameof(Enumerable.OrderByDescending), nameof(Enumerable.ThenBy), nameof(Enumerable.ThenByDescending),
        nameof(Enumerable.ToList), nameof(Enumerable.ToArray), nameof(Enumerable.Distinct),
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> Keyed = new[]
    {
        nameof(Enumerable.Min), nameof(Enumerable.Max), nameof(Enumerable.OrderBy), nameof(Enumerable.OrderByDescending),
        nameof(Enumerable.ThenBy), nameof(Enumerable.ThenByDescending),
    }.ToFrozenSet(StringComparer.Ordinal);

    // The public key tokens of the framework assemblies.
    private static readonly FrozenSet<string> FrameworkTokens = new[]
    {
        "b03f5f7f11d50a3a", "7cec85d7bea7798e", "cc7b13ffcd2ddd51", "31bf3856ad364e35",
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly AdminEntityCatalog _catalog;
    private readonly AdminMcpOptions _options;
    private readonly IReadOnlySet<string> _excluded;
    private readonly FrozenDictionary<string, McpEntityView> _views;
    private readonly List<string> _startErrors = [];

    /// <summary>The exposure of the host: the EF model of each context gives the mapped properties and the write facts.</summary>
    public McpEntityExposure(AdminEntityCatalog catalog, AdminMcpOptions options, IServiceProvider services)
        : this(catalog, options, Mapped(catalog, services), Models(services))
    {
    }

    /// <summary>
    /// The exposure with the mapped properties of each entity (null: no EF model, only auto-properties are trusted) and
    /// the write facts of its EF model (null or no function: no field is writable over MCP).
    /// </summary>
    internal McpEntityExposure(AdminEntityCatalog catalog, AdminMcpOptions options, Func<AdminEntity, IReadOnlySet<MemberInfo>?> mapped, Func<AdminEntity, AdminEntityWriteModel?>? models = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(mapped);
        _catalog = catalog;
        _options = options;
        _excluded = options.Excluded;
        _views = catalog.Entities.Where(e => !_excluded.Contains(e.Key)).ToFrozenDictionary(e => e.Key, e => Build(e, mapped(e), models?.Invoke(e)), StringComparer.Ordinal);
    }

    /// <summary>The start errors of the write opt-ins (ADR-0024, amendment "entity write tools"); the options validator reports them.</summary>
    public IReadOnlyList<string> StartErrors => _startErrors;

    private static Func<AdminEntity, AdminEntityWriteModel?> Models(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return entity => entity.WriteModel(services);
    }

    /// <summary>The view of a registered entity that is not excluded.</summary>
    /// <exception cref="InvalidOperationException">The entity is excluded or not registered (a tool bug).</exception>
    public McpEntityView View(AdminEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return _views.TryGetValue(entity.Key, out var view) && ReferenceEquals(view.Entity, entity)
            ? view
            : throw new InvalidOperationException($"AdminKit MCP: the entity '{entity.Key}' is excluded or not registered.");
    }

    /// <summary>True when the getter of a member over <paramref name="owner"/> crosses (for the tests).</summary>
    internal bool Crosses(AdminEntity owner, LambdaExpression getter, bool skipRoot, IReadOnlySet<MemberInfo>? mapped) =>
        new Walk(this, mapped, skipRoot ? getter.Parameters[0] : null, owner).Crosses(getter);

    private static Func<AdminEntity, IReadOnlySet<MemberInfo>?> Mapped(AdminEntityCatalog catalog, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(services);

        // The implicit references are found by the model check (cached, no database query).
        _ = catalog.CheckModel(services);
        var byContext = new Dictionary<Type, IReadOnlySet<MemberInfo>?>();
        return entity =>
        {
            if (!byContext.TryGetValue(entity.ContextType, out var set))
            {
                byContext[entity.ContextType] = set = entity.MappedProperties(services);
            }

            return set;
        };
    }

    private McpEntityView Build(AdminEntity entity, IReadOnlySet<MemberInfo>? mapped, AdminEntityWriteModel? model)
    {
        var crossing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in entity.Columns.Concat(entity.Fields))
        {
            if (Crosses(entity, member.Getter, skipRoot: true, mapped))
            {
                crossing.Add(member.Key);
            }
        }

        var title = entity.TitleGetter is { } t && Crosses(entity, t, skipRoot: true, mapped);
        var hidden = new HashSet<AdminEntityReference>();
        foreach (var reference in entity.Columns.Concat(entity.Fields).Select(m => m.Reference).OfType<AdminEntityReference>().Distinct())
        {
            if ((reference.Target is { } target && _excluded.Contains(target.Key))
                || reference.Expressions.Any(e => Crosses(entity, e, skipRoot: false, mapped)))
            {
                hidden.Add(reference);
            }
        }

        var children = new List<McpChildView>(entity.Children.Count);
        foreach (var set in entity.Children)
        {
            var registrations = Registrations(set.ChildType);
            var omitted = registrations.Count == 0 || registrations.Any(r => _excluded.Contains(r.Key));
            var sensitive = Sensitive(registrations);
            var masked = set.Columns.Where(c => sensitive.Contains(c.Key) || Crosses(entity, c.Getter, skipRoot: false, mapped))
                .Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
            children.Add(new McpChildView(set.Key, omitted, registrations, masked));
        }

        return new McpEntityView(entity, crossing, title, hidden, children, BuildWrites(entity, crossing, title, model));
    }

    /// <summary>The registered entities whose CLR type is <paramref name="type"/>, a base type or a derived type, in any context.</summary>
    internal List<AdminEntity> Registrations(Type type) =>
        IsSimple(type) || type == typeof(object) || IsFramework(type)
            ? []
            : [.. _catalog.Entities.Where(e => e.EntityType.IsAssignableFrom(type) || type.IsAssignableFrom(e.EntityType))];

    /// <summary>The union of the sensitive keys of the registrations.</summary>
    internal static HashSet<string> Sensitive(IEnumerable<AdminEntity> registrations)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entity in registrations)
        {
            keys.UnionWith(entity.SensitiveKeys);
            keys.UnionWith(entity.Columns.Concat(entity.Fields).Where(m => m.Sensitive || m.MarkedSensitive).Select(m => m.Key));
        }

        return keys;
    }

    /// <summary>A value with no members that run host code: a number, text, a Boolean, an enum, a date or time, a GUID, a point of AdminKit.</summary>
    internal static bool IsSimple(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(AdminLatLng) || t == typeof(decimal) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan) || t == typeof(Guid);
    }

    /// <summary>True for a type of the .NET framework (a <c>System</c> assembly with a framework key).</summary>
    internal static bool IsFramework(Type type) => IsFramework(type.Assembly);

    internal static bool IsFramework(Assembly assembly)
    {
        if (assembly == typeof(object).Assembly)
        {
            return true;
        }

        var name = assembly.GetName();
        var token = name.GetPublicKeyToken();
        return name.Name is { } n && (n == "System" || n.StartsWith("System.", StringComparison.Ordinal) || n is "netstandard" or "mscorlib")
            && token is { Length: 8 } && FrameworkTokens.Contains(Convert.ToHexStringLower(token));
    }

    /// <summary>A type of the host (not a simple value and not of the framework). An array of a host type is one too.</summary>
    internal static bool IsHost(Type type) => !IsSimple(type) && !IsFramework(type.HasElementType ? type.GetElementType()! : type);

    /// <summary>True when the type or a generic argument (or an element) is a host type.</summary>
    internal static bool MentionsHost(Type type)
    {
        if (type.HasElementType)
        {
            return MentionsHost(type.GetElementType()!);
        }

        return IsHost(type) || (type.IsGenericType && type.GetGenericArguments().Any(MentionsHost));
    }

    /// <summary>The generic framework types that pass when each type argument passes (a dictionary also needs a simple key).</summary>
    private static readonly FrozenSet<Type> AllowedGenerics = new[]
    {
        typeof(IEnumerable<>), typeof(ICollection<>), typeof(IReadOnlyCollection<>), typeof(IList<>), typeof(IReadOnlyList<>),
        typeof(List<>), typeof(HashSet<>), typeof(ISet<>), typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>),
        typeof(KeyValuePair<,>), typeof(IGrouping<,>), typeof(IOrderedEnumerable<>), typeof(Nullable<>),
        typeof(Tuple<>), typeof(Tuple<,>), typeof(Tuple<,,>), typeof(Tuple<,,,>), typeof(Tuple<,,,,>), typeof(Tuple<,,,,,>), typeof(Tuple<,,,,,,>),
        typeof(ValueTuple<>), typeof(ValueTuple<,>), typeof(ValueTuple<,,>), typeof(ValueTuple<,,,>), typeof(ValueTuple<,,,,>),
        typeof(ValueTuple<,,,,,>), typeof(ValueTuple<,,,,,,>),
    }.ToFrozenSet();

    private static readonly FrozenSet<Type> Dictionaries = new[] { typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>) }.ToFrozenSet();

    /// <summary>
    /// The other framework types that pass: a text builder. Each one is sealed (a host subclass could run host code) and
    /// keeps no object of the caller. A culture is not a type that passes: only the exact framework cultures do (see
    /// <see cref="IsFrameworkCulture"/>).
    /// </summary>
    internal static readonly FrozenSet<Type> AllowedTypes = new[] { typeof(System.Text.StringBuilder) }.ToFrozenSet();

    /// <summary>
    /// True for <c>CultureInfo.InvariantCulture</c>, <c>CurrentCulture</c>, <c>CurrentUICulture</c> or
    /// <c>CultureInfo.GetCultureInfo("name")</c> with a text constant: framework cultures, never a host subclass.
    /// </summary>
    internal static bool IsFrameworkCulture(Expression node) => Strip(node) switch
    {
        MemberExpression { Expression: null, Member: PropertyInfo { Name: nameof(System.Globalization.CultureInfo.InvariantCulture) or nameof(System.Globalization.CultureInfo.CurrentCulture) or nameof(System.Globalization.CultureInfo.CurrentUICulture) } property }
            => property.DeclaringType == typeof(System.Globalization.CultureInfo),
        MethodCallExpression { Object: null, Method: { Name: nameof(System.Globalization.CultureInfo.GetCultureInfo) } method, Arguments: [ConstantExpression { Value: string }] }
            => method.DeclaringType == typeof(System.Globalization.CultureInfo),
        _ => false,
    };

    /// <summary>
    /// True for a type on the fixed allowlist of values that cannot be or hold a host object: a simple value, a byte
    /// array, an array of an allowed type, one of <see cref="AllowedGenerics"/> over allowed types, or one of
    /// <see cref="AllowedTypes"/>. Every other type fails, so private storage (a JSON node, a weak reference) cannot carry
    /// an object. A JSON document or element passes only as a mapped EF property (the walk checks the node).
    /// </summary>
    internal static bool TypeOk(Type type)
    {
        if (IsSimple(type) || type == typeof(byte[]) || AllowedTypes.Contains(type))
        {
            return true;
        }

        if (type.IsArray)
        {
            return type.GetArrayRank() == 1 && TypeOk(type.GetElementType()!);
        }

        if (!type.IsGenericType || !AllowedGenerics.Contains(type.GetGenericTypeDefinition()))
        {
            return false;
        }

        var arguments = type.GetGenericArguments();
        return arguments.All(TypeOk) && (!Dictionaries.Contains(type.GetGenericTypeDefinition()) || IsSimple(arguments[0]));
    }

    /// <summary>The element type of a collection (not text), or null.</summary>
    internal static Type? ElementOf(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    /// <summary>True for an auto-property (the getter is compiler made).</summary>
    internal static bool IsAutoProperty(PropertyInfo property) => property.GetMethod?.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) == true;

    private static Expression? Strip(Expression? node)
    {
        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary)
        {
            node = unary.Operand;
        }

        return node;
    }

    /// <summary>One walk of one getter.</summary>
    private sealed class Walk(McpEntityExposure owner, IReadOnlySet<MemberInfo>? mapped, ParameterExpression? root, AdminEntity entity)
    {
        private bool _crosses;

        public bool Crosses(LambdaExpression getter)
        {
            // A host object as the value: the output would call its ToString.
            if (MentionsHost(getter.ReturnType) || MentionsHost(getter.Body.Type))
            {
                return true;
            }

            _parameter = getter.Parameters[0];
            Visit(getter.Body, value: true);
            if (!_crosses)
            {
                Check(getter.Body, parent: null);
            }

            return _crosses;
        }

        private ParameterExpression? _parameter;
        private readonly Dictionary<Expression, bool> _trust = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ParameterExpression, bool> _parameterTrust = [];

        // The origin pass: every value that is not a simple value must have a trusted origin (transitive). A captured
        // or constant value of a type that is not simple, a host member and a cast are not trusted.
        private void Check(Expression? node, Expression? parent)
        {
            if (node is null || _crosses)
            {
                return;
            }

            // A LINQ call is always checked: it gives its lambda parameters their trust, and a simple result of an untrusted
            // source was computed by unknown code.
            var linq = node is MethodCallExpression { Method: var method } && method.DeclaringType == typeof(Enumerable) && SafeLinq.Contains(method.Name);
            var exempt = (IsSimple(node.Type) && !linq)
                || node is LambdaExpression
                || node.NodeType == ExpressionType.Quote
                || node is ConstantExpression { Value: null }
                || (node is ConstantExpression && parent is MemberExpression);
            if (!exempt && !Trusted(node))
            {
                Cross();
                return;
            }

            foreach (var child in Children(node))
            {
                Check(child, node);
            }
        }

        private static List<Expression?> Children(Expression node) => node switch
        {
            MemberExpression m => [m.Expression],
            MethodCallExpression c => [c.Object, .. c.Arguments],
            UnaryExpression u => [u.Operand],
            BinaryExpression b => [b.Left, b.Right],
            ConditionalExpression c => [c.Test, c.IfTrue, c.IfFalse],
            LambdaExpression l => [l.Body],
            NewExpression n => [.. n.Arguments],
            NewArrayExpression a => [.. a.Expressions],
            TypeBinaryExpression t => [t.Expression],
            _ => [],
        };

        /// <summary>
        /// True when the value has a trusted origin: the getter's parameter, a mapped EF member or a framework member of a
        /// trusted node, a simple constant, a framework culture, a <c>new</c> or a framework call over trusted values, a
        /// result of the fixed LINQ list over a trusted source and trusted arguments, or a lambda parameter of such a call.
        /// </summary>
        private bool Trusted(Expression node)
        {
            if (_trust.TryGetValue(node, out var known))
            {
                return known;
            }

            var result = TrustedCore(node);
            _trust[node] = result;
            return result;
        }

        private bool TrustedCore(Expression node)
        {
            // A LINQ call first: its lambda parameters get the trust of its source, also when the result is a simple value.
            if (node is MethodCallExpression linqCall && linqCall.Method.DeclaringType == typeof(Enumerable) && SafeLinq.Contains(linqCall.Method.Name))
            {
                var source = linqCall.Arguments.Count > 0 && Trusted(linqCall.Arguments[0]);
                foreach (var lambda in linqCall.Arguments.OfType<LambdaExpression>())
                {
                    foreach (var parameter in lambda.Parameters)
                    {
                        _parameterTrust[parameter] = source;
                    }
                }

                return source && linqCall.Arguments.Skip(1).All(a => a is LambdaExpression l ? Trusted(l.Body) : Trusted(a));
            }

            if (IsSimple(node.Type) && node is not ParameterExpression)
            {
                return Children(node).All(c => c is null || c is LambdaExpression || (c is ConstantExpression && node is MemberExpression) || Trusted(c));
            }

            if (IsFrameworkCulture(node))
            {
                return true;
            }

            switch (node)
            {
                case ParameterExpression parameter:
                    return parameter == _parameter || (_parameterTrust.TryGetValue(parameter, out var trusted) && trusted);
                case ConstantExpression constant:
                    return constant.Value is null;
                case DefaultExpression:
                    return true;
                case MemberExpression { Expression: null }:
                    return false;
                case MemberExpression member:
                    if (member.Expression is ConstantExpression || !Trusted(member.Expression!))
                    {
                        return false;
                    }

                    return member.Member is PropertyInfo property
                        && (mapped?.Contains(property) == true || (property.DeclaringType is { } declaring && IsFramework(declaring)));
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary:
                    // A boxing of a simple value, or a conversion of a host object to its own or a base host type (a chain link).
                    return IsSimple(unary.Operand.Type)
                        || (IsHost(unary.Type) && unary.Type.IsAssignableFrom(unary.Operand.Type) && Trusted(unary.Operand));
                case MethodCallExpression call when call.Method.DeclaringType is { } delegateType && typeof(Delegate).IsAssignableFrom(delegateType):
                    return false;
                case MethodCallExpression call when call.Method.DeclaringType is { } frameworkType && IsFramework(frameworkType):
                    return (call.Object is null || Trusted(call.Object)) && call.Arguments.All(Trusted);
                case NewExpression create when create.Constructor?.DeclaringType is { } createdType:
                    // A framework type over trusted values, or a host type from simple values only (like a host method).
                    return create.Arguments.All(Trusted) && (IsFramework(createdType) || create.Arguments.All(a => IsSimple(a.Type)));
                case NewArrayExpression array:
                    return array.Expressions.All(Trusted);
                case ConditionalExpression conditional:
                    return Trusted(conditional.Test) && Trusted(conditional.IfTrue) && Trusted(conditional.IfFalse);
                case BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce:
                    return Trusted(coalesce.Left) && Trusted(coalesce.Right);
                case LambdaExpression lambda:
                    return Trusted(lambda.Body);
                default:
                    return false;
            }
        }

        private void Cross() => _crosses = true;

        private void Visit(Expression? node, bool value)
        {
            if (node is null || _crosses)
            {
                return;
            }

            if (!KnownNodes.Contains(node.NodeType))
            {
                Cross();
                return;
            }

            // A value (not the object of a member chain, not a LINQ source or lambda): only a type that cannot hide a
            // host object passes (an allowlist on types).
            if (value && !Ok(node))
            {
                Cross();
                return;
            }

            switch (node)
            {
                case MemberExpression member:
                    Chain(member);
                    break;
                case MethodCallExpression call:
                    Call(call);
                    break;
                case UnaryExpression unary:
                    Boxing(unary);
                    HostMethod(unary.Method, [unary.Operand]);
                    Visit(unary.Operand, value: true);
                    break;
                case BinaryExpression binary:
                    HostMethod(binary.Method, [binary.Left, binary.Right]);

                    // A reference compare with null runs no host code: the operand is not a value.
                    var nullTest = binary is { NodeType: ExpressionType.Equal or ExpressionType.NotEqual, Method: null }
                        && (IsNull(binary.Left) || IsNull(binary.Right));
                    Visit(binary.Left, value: !nullTest);
                    Visit(binary.Right, value: !nullTest);
                    Visit(binary.Conversion, value: false);
                    break;
                case ConditionalExpression conditional:
                    Visit(conditional.Test, value: true);
                    Visit(conditional.IfTrue, value: true);
                    Visit(conditional.IfFalse, value: true);
                    break;
                case LambdaExpression lambda:
                    Visit(lambda.Body, value: true);
                    break;
                case NewExpression create:
                    New(create);
                    break;
                case NewArrayExpression array:
                    foreach (var item in array.Expressions)
                    {
                        Visit(item, value: true);
                    }

                    break;
                case TypeBinaryExpression test:
                    Visit(test.Expression, value: true);
                    break;
                case ParameterExpression or ConstantExpression or DefaultExpression:
                    break;
                default:
                    Cross();
                    break;
            }
        }

        /// <summary>
        /// True when the value of the node cannot be or hold a host object: a simple value; a conversion of a simple
        /// value; an array, a conditional or a coalesce (each item, branch and operand is checked as a value on its own);
        /// or a type that passes <see cref="TypeOk"/>.
        /// </summary>
        private bool Ok(Expression node) => IsSimple(node.Type) || IsFrameworkCulture(node) || node switch
        {
            // A cast to a container that is not sealed is not an allowed origin of it.
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary =>
                IsSimple(unary.Operand.Type) || (TypeOk(unary.Type) && !Open(unary.Type)),
            NewArrayExpression { NodeType: ExpressionType.NewArrayInit } => true,
            ConditionalExpression => true,
            BinaryExpression { NodeType: ExpressionType.Coalesce } => true,
            LambdaExpression => false,

            // A JSON value only as a mapped EF property: it is read from the database, not built from an object.
            MemberExpression { Member: PropertyInfo property } when IsJson(node.Type) => mapped?.Contains(property) == true,
            _ => TypeOk(node.Type) && (!Open(node.Type) || Origin(node)),
        };

        /// <summary>A framework container that is not sealed (a class or an interface): a host subclass or implementation can stand in it.</summary>
        private static bool Open(Type type) => !type.IsValueType && !type.IsSealed && IsFramework(type);

        /// <summary>
        /// True when a value of a container that is not sealed comes from a known origin: a mapped EF property on a chain
        /// that starts at a parameter, a lambda parameter of the fixed LINQ list, a result of the fixed LINQ list, or a
        /// <c>new</c> of the exact framework type. A captured value, a host member, a cast and any other origin fail.
        /// </summary>
        private bool Origin(Expression node)
        {
            switch (node)
            {
                case MemberExpression { Member: PropertyInfo property } member:
                    if (mapped?.Contains(property) != true)
                    {
                        return false;
                    }

                    var start = member.Expression;
                    while (start is MemberExpression { Member: PropertyInfo inner } next && mapped.Contains(inner))
                    {
                        start = next.Expression;
                    }

                    return start is ParameterExpression;
                case ParameterExpression parameter:
                    return _linqParameters.Contains(parameter);
                case MethodCallExpression call:
                    return call.Method.DeclaringType == typeof(Enumerable) && SafeLinq.Contains(call.Method.Name);
                case NewExpression create:
                    return create.Constructor?.DeclaringType == create.Type && IsFramework(create.Type);
                default:
                    return false;
            }
        }

        private readonly HashSet<ParameterExpression> _linqParameters = [];

        private static bool IsJson(Type type) =>
            (Nullable.GetUnderlyingType(type) ?? type) is var t && (t == typeof(System.Text.Json.JsonDocument) || t == typeof(System.Text.Json.JsonElement));

        private static bool IsNull(Expression node) => Strip(node) is ConstantExpression { Value: null };

        // A chain of member accesses on a base node: every property must be trusted, and for each node on the chain whose
        // type (or element type) is registered, the rest of the chain must not reach an excluded type or a sensitive key.
        private void Chain(MemberExpression node)
        {
            var chain = new List<MemberInfo>();
            var links = new List<Expression>();
            Expression? current = node;
            while (Strip(current) is MemberExpression member)
            {
                CheckBoxing(current);
                chain.Insert(0, member.Member);
                current = member.Expression;
                if (current is not null)
                {
                    links.Add(current);
                }
            }

            // A member of a container that is not sealed runs its code: the container needs a known origin.
            if (links.Any(l => Open(l.Type) && !Origin(l)))
            {
                Cross();
                return;
            }

            CheckBoxing(current);
            var start = Strip(current);
            foreach (var property in chain.OfType<PropertyInfo>())
            {
                if (!Trusted(property))
                {
                    Cross();
                    return;
                }
            }

            for (var i = 0; i < chain.Count; i++)
            {
                var type = i == 0 ? start?.Type : TypeOf(chain[i - 1]);
                if (type is null)
                {
                    continue;
                }

                var isRoot = i == 0 && start is not null && start == root;
                Suffix(type, chain.Skip(i).ToList(), isRoot);
                if (ElementOf(type) is { } element)
                {
                    Suffix(element, [], isRoot);
                }

                if (_crosses)
                {
                    return;
                }
            }

            // The base of the chain: a parameter (no more to check), a constant, or an expression to walk.
            if (start is not null and not ParameterExpression and not ConstantExpression)
            {
                Visit(start, value: false);
            }
        }

        // The checks of one node of type `type` with the rest of the chain. For the root of an entity member only the other
        // registrations of the type count (E9 already checks the sensitive keys of the entity itself).
        private void Suffix(Type type, List<MemberInfo> rest, bool isRoot)
        {
            var registrations = owner.Registrations(type);
            if (isRoot)
            {
                registrations.RemoveAll(r => ReferenceEquals(r, entity));
            }

            if (registrations.Count == 0)
            {
                return;
            }

            if (!isRoot && registrations.Any(r => owner._excluded.Contains(r.Key)))
            {
                Cross();
                return;
            }

            if (rest.Count == 0)
            {
                return;
            }

            var sensitive = Sensitive(registrations);
            for (var j = 1; j <= rest.Count; j++)
            {
                if (sensitive.Contains(AdminEntityExpressions.KeyOf(rest.Take(j))))
                {
                    Cross();
                    return;
                }
            }

            // The chain ends on an object that holds a sensitive member.
            var full = AdminEntityExpressions.KeyOf(rest) + "_";
            if (sensitive.Any(k => k.StartsWith(full, StringComparison.Ordinal)))
            {
                Cross();
            }
        }

        private bool Trusted(PropertyInfo property) =>
            property.DeclaringType is not { } declaring || IsFramework(declaring) || mapped?.Contains(property) == true || IsAutoProperty(property);

        private void Call(MethodCallExpression call)
        {
            var method = call.Method;

            // A delegate runs host code (Func<,>.Invoke is a framework method, its body is not).
            if (method.DeclaringType is { } owner && typeof(Delegate).IsAssignableFrom(owner))
            {
                Cross();
                return;
            }

            CheckBoxing(call.Object);
            var framework = method.DeclaringType is { } d && IsFramework(d);

            // The receiver of a framework indexer is not a value (the indexer calls no member of an element).
            var indexer = framework && method.Name == "get_Item" && call.Object is not null && call.Arguments.All(a => IsSimple(a.Type));

            var linq = framework && method.DeclaringType == typeof(Enumerable) && SafeLinq.Contains(method.Name);

            // The override points of a container that is not sealed, and the receiver or the LINQ source of one with no known origin.
            if ((call.Object is { } self && Open(self.Type) && (method.Name is nameof(ToString) or nameof(Equals) or nameof(GetHashCode) || !Origin(self)))
                || (linq && call.Arguments.Count > 0 && Open(call.Arguments[0].Type) && !Origin(call.Arguments[0])))
            {
                Cross();
                return;
            }

            if (!framework)
            {
                HostMethod(method, [.. call.Arguments, .. call.Object is null ? Array.Empty<Expression>() : [call.Object]]);
            }
            else
            {
                // A virtual member of a host object (ToString, Equals, GetHashCode, CompareTo) runs host code.
                if (!indexer && Strip(call.Object) is { } target && MentionsHost(target.Type))
                {
                    Cross();
                    return;
                }

                if (linq)
                {
                    Linq(call);
                }
                else if (call.Arguments.Any(a => MentionsHost(Strip(a)!.Type)) || (method.IsGenericMethod && method.GetGenericArguments().Any(MentionsHost)))
                {
                    // A host object given to framework code (string.Concat, string.Format, Contains): it can call its members.
                    Cross();
                    return;
                }
            }

            Visit(call.Object, value: !linq && !indexer);
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                // The source and the lambdas of a LINQ method are walked, not values: their results are values of the parent.
                var argument = call.Arguments[i];
                var lambda = argument is LambdaExpression || argument.NodeType == ExpressionType.Quote;
                if (linq && argument is LambdaExpression parameters)
                {
                    _linqParameters.UnionWith(parameters.Parameters);
                }

                Visit(argument, value: !(linq && (i == 0 || lambda)));
            }
        }

        private void Linq(MethodCallExpression call)
        {
            var lambdas = call.Arguments.Select(a => a is UnaryExpression { NodeType: ExpressionType.Quote } q ? q.Operand : a).OfType<LambdaExpression>().ToList();

            // No comparer or other object argument: only the source and the lambdas (and a count for Take, Skip, ElementAt).
            if (call.Arguments.Skip(1).Any(a => a is not LambdaExpression && !IsSimple(a.Type)))
            {
                Cross();
                return;
            }

            if (Keyed.Contains(call.Method.Name))
            {
                var key = lambdas.Count > 0 ? lambdas[^1].ReturnType : ElementOf(call.Arguments[0].Type);
                if (key is null || MentionsHost(key))
                {
                    Cross();
                }
            }
        }

        // A conversion of a host object to a type that is not a host type (object, an interface of the framework): framework
        // code can then call its ToString or Equals (string.Concat, string.Format with an array, a conditional, ??).
        private void Boxing(UnaryExpression unary)
        {
            if (unary is { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs }
                && MentionsHost(unary.Operand.Type) && !MentionsHost(unary.Type))
            {
                Cross();
            }
        }

        private void CheckBoxing(Expression? node)
        {
            while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary)
            {
                Boxing(unary);
                node = unary.Operand;
            }
        }

        // A method, operator or conversion of a host type crosses when its object or an argument is not a simple value.
        private void HostMethod(MethodInfo? method, IReadOnlyList<Expression> values)
        {
            if (method is { DeclaringType: { } declaring } && !IsFramework(declaring) && values.Any(v => !IsSimple(v.Type)))
            {
                Cross();
            }
        }

        private void New(NewExpression create)
        {
            if (create.Constructor is { DeclaringType: { } declaring })
            {
                if (!IsFramework(declaring) && create.Arguments.Any(a => !IsSimple(a.Type)))
                {
                    Cross();
                    return;
                }

                if (IsFramework(declaring) && create.Arguments.Any(a => MentionsHost(Strip(a)!.Type)))
                {
                    Cross();
                    return;
                }
            }

            foreach (var argument in create.Arguments)
            {
                Visit(argument, value: true);
            }
        }

        private static Type? TypeOf(MemberInfo member) => member switch
        {
            PropertyInfo p => p.PropertyType,
            FieldInfo f => f.FieldType,
            _ => null,
        };
    }
}
