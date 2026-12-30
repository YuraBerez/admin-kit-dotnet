using System.Linq.Expressions;
using System.Reflection;
using AdminKit.Entities;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// What the MCP write tools may write on one entity (ADR-0024, amendment "entity write tools"): the MCP-writable field
/// keys for create and update, the target entity of each writable foreign key field, the concurrency token types and
/// the root member names that the base scope or a query filter reads. Only strings, flags, types and entities.
/// </summary>
internal sealed class McpWriteView(
    IReadOnlySet<string> onCreate,
    IReadOnlySet<string> onUpdate,
    IReadOnlyDictionary<string, AdminEntity> references,
    IReadOnlyList<Type>? tokenTypes,
    IReadOnlyDictionary<string, IReadOnlyList<string>> navigations,
    bool trustsHandler)
{
    public static readonly McpWriteView None = new(
        new HashSet<string>(),
        new HashSet<string>(),
        new Dictionary<string, AdminEntity>(),
        null,
        new Dictionary<string, IReadOnlyList<string>>(),
        trustsHandler: false);

    /// <summary>The field keys that <c>create_row</c> may set.</summary>
    public IReadOnlySet<string> OnCreate { get; } = onCreate;

    /// <summary>The field keys that <c>update_row</c> may change.</summary>
    public IReadOnlySet<string> OnUpdate { get; } = onUpdate;

    /// <summary>The target entity of each MCP-writable foreign key field: a value must be a row in the scope of the target.</summary>
    public IReadOnlyDictionary<string, AdminEntity> References { get; } = references;

    /// <summary>The CLR types of the concurrency tokens in model order, or null when the EF model is not known.</summary>
    public IReadOnlyList<Type>? TokenTypes { get; } = tokenTypes;

    /// <summary>The properties that each navigation of the entity reads (for the walk of the base scope at call time).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Navigations { get; } = navigations;

    /// <summary>True with <see cref="AdminMcpEntityOptions.TrustHandler"/>: an expression that the walk cannot read does not block the fields.</summary>
    public bool TrustsHandler { get; } = trustsHandler;

    /// <summary>The MCP-writable field keys of the verb.</summary>
    public IReadOnlySet<string> Writable(bool create) => create ? OnCreate : OnUpdate;
}

/// <summary>
/// The properties of the entity that a query filter or the base scope reads (ADR-0024, amendment "entity write tools").
/// A separate collector, not the crossing walk: it collects the root member names of the row parameter. A subtree that
/// does not touch the row is a value (a captured value, a member of the context, the query root). A navigation is a
/// read of its foreign key. A node that touches the row and that the collector does not know (an invoke, a delegate, a
/// method or a constructor of host code, a block) makes the result unreadable: every field counts as read, unless the
/// entity trusts its handler (then only the names that the collector read count).
/// </summary>
internal sealed class McpFilterReads
{
    // The key of the EF Core assemblies (Microsoft.EntityFrameworkCore and its relational and provider parts).
    private const string EfToken = "adb9793829ddae60";

    private readonly Type _entity;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _navigations;

    private McpFilterReads(Type entity, IReadOnlyDictionary<string, IReadOnlyList<string>> navigations)
    {
        _entity = entity;
        _navigations = navigations;
    }

    /// <summary>The root member names that the expressions read from a row of the entity.</summary>
    public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

    /// <summary>True when an expression has a node that the collector cannot read.</summary>
    public bool Unreadable { get; private set; }

    /// <summary>Collects the reads of <paramref name="expressions"/> (filters and a scope query expression).</summary>
    public static McpFilterReads Collect(Type entity, IEnumerable<Expression?> expressions, IReadOnlyDictionary<string, IReadOnlyList<string>> navigations)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(expressions);
        ArgumentNullException.ThrowIfNull(navigations);
        var reads = new McpFilterReads(entity, navigations);
        foreach (var expression in expressions)
        {
            reads.Visit(expression);
        }

        return reads;
    }

    /// <summary>A result whose reads are not known (fail closed).</summary>
    public static McpFilterReads Unknown(Type entity) => new(entity, new Dictionary<string, IReadOnlyList<string>>()) { Unreadable = true };

    /// <summary>
    /// True when the field's root member is read, or when the reads are not known and <paramref name="trusted"/> is false.
    /// <paramref name="trusted"/> (the entity trusts its handler, <c>TrustHandler()</c>) waives only that fallback: the
    /// members that were read stay read.
    /// </summary>
    public bool Reads(AdminEntityMember field, bool trusted = false) =>
        (Unreadable && !trusted) || field.Path is not { Count: > 0 } path || Names.Contains(path[0].Name);

    private bool IsRow(ParameterExpression parameter) =>
        parameter.Type != typeof(object) && (parameter.Type.IsAssignableFrom(_entity) || _entity.IsAssignableFrom(parameter.Type));

    private bool Touches(Expression node)
    {
        var finder = new RowFinder(this);
        finder.Visit(node);
        return finder.Found;
    }

    private static Expression? Strip(Expression? node)
    {
        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs, Method: null } unary)
        {
            node = unary.Operand;
        }

        return node;
    }

    internal static bool Trusted(Type? type)
    {
        if (type is null)
        {
            return false;
        }

        if (McpEntityExposure.IsFramework(type))
        {
            return true;
        }

        var name = type.Assembly.GetName();
        return name.Name?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true
            && name.GetPublicKeyToken() is { Length: 8 } token && string.Equals(Convert.ToHexStringLower(token), EfToken, StringComparison.Ordinal);
    }

    private void Visit(Expression? node)
    {
        // The walk goes on after an unreadable node: TrustHandler() waives only the fallback, so the names that the
        // collector can read must all be known.
        if (node is null || !Touches(node))
        {
            // A value: it does not read the row.
            return;
        }

        switch (node)
        {
            case ParameterExpression:
                // The whole row as a value (a comparison of rows, a row given to a method): every field can matter.
                Unreadable = true;
                break;
            case MemberExpression member:
                Member(member);
                break;
            case MethodCallExpression call:
                Call(call);
                break;
            case LambdaExpression lambda:
                Visit(lambda.Body);
                break;
            case UnaryExpression unary:
                Host(unary.Method);
                Visit(unary.Operand);
                break;
            case BinaryExpression binary:
                Host(binary.Method);
                Visit(binary.Left);
                Visit(binary.Right);
                Visit(binary.Conversion);
                break;
            case ConditionalExpression conditional:
                Visit(conditional.Test);
                Visit(conditional.IfTrue);
                Visit(conditional.IfFalse);
                break;
            case TypeBinaryExpression test:
                Visit(test.Expression);
                break;
            case NewExpression create:
                Host(create.Constructor);
                foreach (var argument in create.Arguments)
                {
                    Visit(argument);
                }

                break;
            case NewArrayExpression array:
                foreach (var item in array.Expressions)
                {
                    Visit(item);
                }

                break;
            default:
                // An invoke, a block, an index, an extension that touches the row, any other node: fail closed.
                Unreadable = true;
                break;
        }
    }

    private void Host(MethodBase? method)
    {
        if (method is not null && !Trusted(method.DeclaringType))
        {
            Unreadable = true;
        }
    }

    private void Member(MemberExpression node)
    {
        var chain = new List<MemberInfo>();
        Expression? current = node;
        while (Strip(current) is MemberExpression member)
        {
            chain.Insert(0, member.Member);
            current = member.Expression;
        }

        if (Strip(current) is ParameterExpression parameter && IsRow(parameter))
        {
            var first = chain[0].Name;
            Names.Add(first);
            if (_navigations.TryGetValue(first, out var keys))
            {
                Names.UnionWith(keys);
            }

            return;
        }

        Visit(current);
    }

    private void Call(MethodCallExpression call)
    {
        var method = call.Method;
        if (method.DeclaringType == typeof(Microsoft.EntityFrameworkCore.EF) && method.Name == nameof(Microsoft.EntityFrameworkCore.EF.Property)
            && Strip(call.Arguments[0]) is ParameterExpression parameter && IsRow(parameter)
            && call.Arguments[1] is ConstantExpression { Value: string name })
        {
            Names.Add(name);
            if (_navigations.TryGetValue(name, out var keys))
            {
                Names.UnionWith(keys);
            }

            return;
        }

        if (method.DeclaringType is { } owner && typeof(Delegate).IsAssignableFrom(owner))
        {
            Unreadable = true;
            return;
        }

        Host(method);
        Visit(call.Object);
        foreach (var argument in call.Arguments)
        {
            Visit(argument);
        }
    }

    /// <summary>Finds a row parameter in a subtree.</summary>
    private sealed class RowFinder(McpFilterReads owner) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node) => Found ? node : base.Visit(node);

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= owner.IsRow(node);
            return node;
        }

        protected override Expression VisitExtension(Expression node)
        {
            // A query root (the set of the context) visits no child. An extension node that cannot be walked counts as a
            // row read, so the collector fails closed on it.
            try
            {
                return base.VisitExtension(node);
            }
            catch (ArgumentException)
            {
                Found = true;
                return node;
            }
        }
    }
}

/// <summary>The write part of the exposure: the MCP-writable fields and the start checks of the write opt-ins.</summary>
internal sealed partial class McpEntityExposure
{
    /// <summary>The views of the write tools of an entity, and the start errors of its opt-ins.</summary>
    private McpWriteView BuildWrites(AdminEntity entity, HashSet<string> crossing, bool titleCrosses, AdminEntityWriteModel? model)
    {
        var opts = _options.Entities.TryGetValue(entity.Key, out var o) ? o : null;
        var where = $"AddMcp: Entity(\"{entity.Key}\")";
        var trusts = opts?.TrustsHandler == true;
        if (model is null)
        {
            return new McpWriteView(new HashSet<string>(), new HashSet<string>(), new Dictionary<string, AdminEntity>(), null, new Dictionary<string, IReadOnlyList<string>>(), trusts);
        }

        McpFilterReads reads;
        try
        {
            reads = McpFilterReads.Collect(entity.EntityType, [.. model.QueryFilters, model.Scope], model.Navigations);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            reads = McpFilterReads.Unknown(entity.EntityType);
        }

        var unreadable = reads.Unreadable || model.ScopeFailed;
        var sensitive = Sensitive(Registrations(entity.EntityType));
        var references = new Dictionary<string, AdminEntity>(StringComparer.Ordinal);
        var why = new Dictionary<string, string>(StringComparer.Ordinal);
        var onCreate = new HashSet<string>(StringComparer.Ordinal);
        var onUpdate = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in entity.Fields)
        {
            if (Refusal(entity, field, model, crossing, sensitive, reads, unreadable, trusts, references) is { } refusal)
            {
                why[field.Key] = refusal;
                continue;
            }

            if (field.CanWrite(create: true))
            {
                onCreate.Add(field.Key);
            }

            if (field.CanWrite(create: false))
            {
                onUpdate.Add(field.Key);
            }
        }

        if (opts is not null)
        {
            StartChecks(entity, opts, where, model, titleCrosses, unreadable, why);
        }

        return new McpWriteView(onCreate, onUpdate, references, model.TokenTypes, model.Navigations, trusts);
    }

    /// <summary>Why a field is not MCP-writable, or null when it is. A writable foreign key field adds its target.</summary>
    private string? Refusal(
        AdminEntity entity,
        AdminEntityMember field,
        AdminEntityWriteModel model,
        HashSet<string> crossing,
        HashSet<string> sensitive,
        McpFilterReads reads,
        bool unreadable,
        bool trusts,
        Dictionary<string, AdminEntity> references)
    {
        if (!field.CanWrite(create: true) && !field.CanWrite(create: false))
        {
            return "the form cannot write it";
        }

        if (field.ComputedSetter is not null)
        {
            return "its setter is host code";
        }

        if (!model.Fields.TryGetValue(field.Key, out var facts) || !facts.Scalar)
        {
            return "its path is not one mapped property of the entity or of an owned type of it";
        }

        if (field.Sensitive || field.MarkedSensitive || sensitive.Contains(field.Key) || crossing.Contains(field.Key))
        {
            return "it is sensitive";
        }

        if (entity.SoftDelete is { } soft && (string.Equals(soft.Key, field.Key, StringComparison.Ordinal) || SamePath(soft, field)))
        {
            return "it is the soft-delete member";
        }

        // TrustHandler() waives only the fallback for a filter or scope that MCP cannot read; a member that was read stays read.
        if ((unreadable && !trusts) || reads.Reads(field, trusted: trusts))
        {
            return "a query filter or the base scope reads it";
        }

        if (facts.ForeignKey is { } key)
        {
            var targets = Registrations(key.Principal);
            if (!key.Simple || targets is not [var target] || target.ContextType != entity.ContextType || _excluded.Contains(target.Key))
            {
                return "it is a foreign key that is not one column to the primary key of one registered entity of the same context that MCP shows";
            }

            references[field.Key] = target;
        }

        return null;
    }

    private static bool SamePath(AdminEntityMember a, AdminEntityMember b) =>
        a.Path is { } x && b.Path is { } y && x.Count == y.Count && x.Zip(y).All(p => AdminMemberComparer.Instance.Equals(p.First, p.Second));

    private void StartChecks(AdminEntity entity, AdminMcpEntityOptions opts, string where, AdminEntityWriteModel model, bool titleCrosses, bool unreadable, Dictionary<string, string> why)
    {
        var deleteId = entity.Permission(AdminEntityVerbs.Delete);
        var restoreId = entity.Permission(AdminEntityVerbs.Restore);
        var delete = opts.Actions.Contains(deleteId);
        var write = opts.CanCreate || opts.CanUpdate || delete;
        if (opts.TrustsHandler && !entity.HasHandler)
        {
            _startErrors.Add($"{where}: TrustHandler() needs an entity with a write handler (UseHandler). Remove the call.");
        }

        if (entity.HasHandler && write && !opts.TrustsHandler)
        {
            _startErrors.Add($"{where}: the entity writes through a handler (UseHandler), which MCP cannot check. Call TrustHandler() to accept that the handler owns the delete cascade and the scope, or remove the write opt-ins. The MCP field rules still apply.");
        }

        if ((opts.CanCreate || opts.CanUpdate) && unreadable && !opts.TrustsHandler)
        {
            _startErrors.Add($"{where}: a query filter or the base scope (Query) of the entity has an expression that MCP cannot read, so it cannot know which fields keep a row in its scope. Write the filter with members of the entity and values only, or remove AllowCreate() and AllowUpdate().");
        }

        if (opts.CanCreate && entity.Has(AdminEntityOperations.Create))
        {
            foreach (var field in entity.WritableFields(create: true).Where(f => f.IsRequired && why.ContainsKey(f.Key)))
            {
                _startErrors.Add($"{where}: AllowCreate() needs every required field, but MCP cannot write the field '{field.Key}': {why[field.Key]}. Set the value in a handler or a SaveChanges interceptor and make the field not writable on create, or remove AllowCreate().");
            }
        }

        if (delete && model.DeleteDependents.Count > 0 && !opts.TrustsHandler)
        {
            _startErrors.Add($"{where}: AllowActions(\"{deleteId}\") is not allowed: a delete of the entity also deletes or changes rows of other types ({string.Join(", ", model.DeleteDependents)}), which MCP must not touch. EF sets the foreign key of a tracked optional dependent to null on the delete with ClientSetNull (the default), Restrict and NoAction too. Use a soft delete, set OnDelete(DeleteBehavior.ClientNoAction) on an optional foreign key or Restrict on a required one to get in_use, or remove the action.");
        }

        if (delete && titleCrosses)
        {
            _startErrors.Add($"{where}: AllowActions(\"{deleteId}\") is not allowed: the title reads another entity or host code, and the delete audit entry stores the title. Change the title or remove the action.");
        }

        if (opts.Actions.Contains(restoreId) && titleCrosses)
        {
            _startErrors.Add($"{where}: AllowActions(\"{restoreId}\") is not allowed: the title reads another entity or host code, and the restore audit entry stores the title. Change the title or remove the action.");
        }
    }
}
