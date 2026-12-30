using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AdminKit.Audit;
using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests.Architecture;

/// <summary>One forbidden reference: the method whose IL has it, and the member.</summary>
internal sealed record BoundaryViolation(string Type, string Method, string Member)
{
    public override string ToString() => $"{Type}.{Method} -> {Member}";
}

/// <summary>
/// Reads the IL of the tool types (ADR-0024, D5, D8): every <c>call</c>, <c>callvirt</c>, <c>newobj</c>,
/// <c>ldftn</c>, <c>ldvirtftn</c> and <c>ldtoken</c> token is resolved with the generic context of its method (a
/// token that does not resolve is a violation, never skipped), also in the nested types that the compiler makes
/// (async state machines, closures, the static lambda cache, local functions, expression trees). A tool reads
/// rows only through <c>AdminMcpRows</c> and the audit log only through <c>AdminMcpAuditReads</c>.
/// </summary>
internal static class BoundaryScanner
{
    /// <summary>
    /// The methods of <see cref="IAdminEntityService"/> that a tool may call: only the scope guard. The writes go
    /// through <c>AdminMcpWrites</c>, which requires a write tool and a token that can write.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedServiceMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IAdminEntityService.InScopeAsync),
    };

    /// <summary>The write methods of the entity service; a tool reaches them through <c>AdminMcpWrites</c>.</summary>
    public static readonly IReadOnlySet<string> ServiceWriteMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IAdminEntityService.CreateAsync),
        nameof(IAdminEntityService.UpdateAsync),
        nameof(IAdminEntityService.DeleteAsync),
        nameof(IAdminEntityService.RestoreAsync),
        nameof(IAdminEntityService.PreviewCreateAsync),
        nameof(IAdminEntityService.PreviewUpdateAsync),
    };

    /// <summary>The read methods of <see cref="AdminEntity"/> and <see cref="AdminEntityChildSet"/> that a tool may not call.</summary>
    public static readonly IReadOnlySet<string> DeniedEntityMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(AdminEntity.QueryAsync),
        nameof(AdminEntity.FindAsync),
        nameof(AdminEntity.ReadableRows),
        nameof(AdminEntity.ExportAsync),
        nameof(AdminEntity.SearchReferenceAsync),
        nameof(AdminEntityChildSet.LoadAsync),
    };

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    private static readonly HashSet<short> Scanned =
    [
        OpCodes.Call.Value, OpCodes.Callvirt.Value, OpCodes.Newobj.Value, OpCodes.Ldftn.Value, OpCodes.Ldvirtftn.Value,
        OpCodes.Ldtoken.Value, OpCodes.Jmp.Value, OpCodes.Ldsfld.Value, OpCodes.Stsfld.Value, OpCodes.Ldsflda.Value,
        OpCodes.Constrained.Value, OpCodes.Initobj.Value, OpCodes.Box.Value, OpCodes.Newarr.Value, OpCodes.Castclass.Value,
        OpCodes.Isinst.Value,
    ];

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The violations of <paramref name="roots"/> and their nested types. A call into another method of
    /// <paramref name="follow"/> (an assembly) outside <paramref name="trusted"/> namespaces is scanned too.
    /// </summary>
    public static IReadOnlyList<BoundaryViolation> Scan(IEnumerable<Type> roots, Assembly? follow = null, params string[] trusted) =>
        ScanMethods(roots.Select(Outermost).SelectMany(WithNested).Distinct().SelectMany(MethodsOf), follow, trusted, extra: null, trustedMethods: null);

    /// <summary>
    /// The violations of one registered tool: everything that its method reaches in its own assembly (outside
    /// <paramref name="trusted"/>), the compiler types of its lambdas and state machines too. A tool that is not a
    /// <c>Write</c> tool may not reach a write: <c>AdminMcpWrites</c> or a write of the entity service.
    /// </summary>
    public static IReadOnlyList<BoundaryViolation> ScanTool(MethodInfo method, AdminKit.Mcp.Pipeline.AdminMcpToolKind kind, params string[] trusted) =>
        ScanTool(method, kind, trustedMethods: null, trusted);

    /// <summary>
    /// As <see cref="ScanTool(MethodInfo, AdminKit.Mcp.Pipeline.AdminMcpToolKind, string[])"/>, with an allow-list of exact methods that the scan
    /// does not enter (the audited write path of a package: the flags service). A method is trusted by its module and
    /// metadata token, which is its declaring type, its assembly and its signature, never by its name or namespace.
    /// </summary>
    public static IReadOnlyList<BoundaryViolation> ScanTool(MethodInfo method, AdminKit.Mcp.Pipeline.AdminMcpToolKind kind, IReadOnlyCollection<MethodBase>? trustedMethods, params string[] trusted)
    {
        ArgumentNullException.ThrowIfNull(method);
        Func<MemberInfo, string?>? extra = kind == AdminKit.Mcp.Pipeline.AdminMcpToolKind.Write ? null : WriteOfAReadTool;
        return ScanMethods([method], method.Module.Assembly, trusted, extra, trustedMethods);
    }

    /// <summary>The outermost declaring type: a lambda of a tool is in a nested compiler type of it.</summary>
    public static Type Outermost(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        while (type.DeclaringType is { } outer)
        {
            type = outer;
        }

        return type;
    }

    private static string? WriteOfAReadTool(MemberInfo member) => member switch
    {
        MethodBase m when m.DeclaringType == typeof(AdminKit.Mcp.Pipeline.AdminMcpWrites) => $"AdminMcpWrites.{m.Name} (a write in a tool that is not a Write tool)",
        MethodBase m when m.DeclaringType is { } t && typeof(IAdminEntityService).IsAssignableFrom(t) && ServiceWriteMethods.Contains(m.Name) => $"{t.Name}.{m.Name} (a write in a tool that is not a Write tool)",

        // The scope guard of deleted rows is the restore preview of the write tools.
        MethodBase m when m.DeclaringType is { } t && typeof(IAdminEntityService).IsAssignableFrom(t) && m.Name == nameof(IAdminEntityService.InScopeAsync)
            && m.GetParameters().Any(p => p.ParameterType == typeof(bool)) => $"{t.Name}.{m.Name}(deleted) (a write in a tool that is not a Write tool)",
        MethodBase m when m.DeclaringType == typeof(AdminKit.FeatureFlags.FlagsService) && m.Name is "SetAsync" or "ResetAsync" => $"FlagsService.{m.Name} (a write in a tool that is not a Write tool)",
        _ => null,
    };

    private static IEnumerable<MethodBase> MethodsOf(Type type) => type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All));

    private static List<BoundaryViolation> ScanMethods(IEnumerable<MethodBase> start, Assembly? follow, string[] trusted, Func<MemberInfo, string?>? extra, IReadOnlyCollection<MethodBase>? trustedMethods)
    {
        var violations = new List<BoundaryViolation>();
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>();
        void Add(MethodBase method)
        {
            if (seen.Add(method))
            {
                queue.Enqueue(method);
            }
        }

        foreach (var method in start)
        {
            Add(method);
        }

        while (queue.TryDequeue(out var method))
        {
            // The body of an async method or an iterator is in its state machine type.
            if (method.GetCustomAttribute<StateMachineAttribute>() is { StateMachineType: { } machine })
            {
                foreach (var body in WithNested(machine).SelectMany(MethodsOf))
                {
                    Add(body);
                }
            }

            var owner = method.DeclaringType!;
            if (method.GetCustomAttributes(typeof(UnsafeAccessorAttribute), inherit: false).Length > 0)
            {
                violations.Add(new BoundaryViolation(Name(owner), method.Name, "[UnsafeAccessor]"));
            }

            foreach (var reference in References(method, violations))
            {
                if (Denied(reference) is { } why)
                {
                    violations.Add(new BoundaryViolation(Name(owner), method.Name, why));
                }

                if (extra?.Invoke(reference) is { } write)
                {
                    violations.Add(new BoundaryViolation(Name(owner), method.Name, write));
                }

                if (follow is not null)
                {
                    Follow(reference);
                }
            }
        }

        return violations;

        bool IsTrustedMethod(MethodBase callee) =>
            trustedMethods?.Any(t => t.Module == callee.Module && t.MetadataToken == callee.MetadataToken) == true;

        bool Followed(Type? type) =>
            type is not null && type.Assembly == follow && !TrustedTypes.Contains(Outermost(type))
            && !trusted.Any(n => type.Namespace?.StartsWith(n, StringComparison.Ordinal) == true);

        // The constructors (and the static constructor) of a package type that the code names: in a field
        // token, an ldtoken, a generic argument or a newobj.
        void AddConstructors(Type? type)
        {
            if (type is null || type.IsGenericParameter)
            {
                return;
            }

            if (type.HasElementType)
            {
                AddConstructors(type.GetElementType());
                return;
            }

            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    AddConstructors(argument);
                }

                type = type.GetGenericTypeDefinition();
            }

            if (!Followed(type))
            {
                return;
            }

            if (type.TypeInitializer is { } initializer)
            {
                Add(initializer);
            }

            foreach (var constructor in type.GetConstructors(All))
            {
                Add(constructor);
            }
        }

        void Follow(MemberInfo reference)
        {
            switch (reference)
            {
                case MethodBase callee:
                    AddConstructors(callee.DeclaringType);
                    if (callee is MethodInfo { IsGenericMethod: true } generic)
                    {
                        foreach (var argument in generic.GetGenericArguments())
                        {
                            AddConstructors(argument);
                        }
                    }

                    if (Followed(callee.DeclaringType) && !IsTrustedMethod(callee))
                    {
                        Add(callee is MethodInfo { IsGenericMethod: true } g ? g.GetGenericMethodDefinition() : callee);
                    }

                    // A virtual, abstract or interface method of the package: every override and implementation in it.
                    if (callee is MethodInfo { IsVirtual: true } dispatched && dispatched.DeclaringType is { } declaring && declaring.Assembly == follow)
                    {
                        foreach (var implementation in Implementations(dispatched, follow!).Where(m => Followed(m.DeclaringType)))
                        {
                            Add(implementation);
                        }
                    }

                    break;
                case FieldInfo field:
                    AddConstructors(field.DeclaringType);
                    AddConstructors(field.FieldType);
                    break;
                case Type type:
                    AddConstructors(type);
                    break;
            }
        }
    }

    /// <summary>
    /// Types of the package whose own calls are reviewed: <c>AdminMcpToolRegistration.Create</c> reads
    /// <c>Delegate.Method</c> to keep the tool method for this scan.
    /// </summary>
    private static readonly HashSet<Type> TrustedTypes = [typeof(AdminMcpToolRegistration)];

    /// <summary>The overrides and implementations of <paramref name="method"/> in the types of <paramref name="assembly"/>.</summary>
    private static IEnumerable<MethodInfo> Implementations(MethodInfo method, Assembly assembly)
    {
        var declaring = method.DeclaringType!;
        var definition = declaring.IsGenericType ? declaring.GetGenericTypeDefinition() : declaring;
        foreach (var type in assembly.GetTypes().Where(t => !t.IsInterface && !t.ContainsGenericParameters || t.IsGenericTypeDefinition && !t.IsInterface))
        {
            if (definition.IsInterface)
            {
                foreach (var face in type.GetInterfaces().Where(i => (i.IsGenericType ? i.GetGenericTypeDefinition() : i) == definition))
                {
                    var map = type.GetInterfaceMap(face);
                    for (var i = 0; i < map.InterfaceMethods.Length; i++)
                    {
                        if (map.InterfaceMethods[i].MetadataToken == method.MetadataToken && map.TargetMethods[i].DeclaringType == type)
                        {
                            yield return map.TargetMethods[i];
                        }
                    }
                }
            }
            else
            {
                var baseToken = method.GetBaseDefinition().MetadataToken;
                foreach (var candidate in type.GetMethods(All).Where(m => m.IsVirtual && m.Name == method.Name))
                {
                    if (candidate.GetBaseDefinition().MetadataToken == baseToken && candidate.GetBaseDefinition().Module == method.Module)
                    {
                        yield return candidate;
                    }
                }
            }
        }
    }

    /// <summary>The reason a member is denied in a tool type, or null.</summary>
    public static string? Denied(MemberInfo member)
    {
        switch (member)
        {
            case MethodBase method:
                var types = new List<Type>();
                if (method.DeclaringType is { } declaring)
                {
                    types.Add(declaring);
                }

                if (method is MethodInfo info && info.GetBaseDefinition().DeclaringType is { } baseType)
                {
                    types.Add(baseType);
                }

                var name = $"{method.DeclaringType?.Name}.{method.Name}";
                foreach (var type in types)
                {
                    if (typeof(IAdminEntityService).IsAssignableFrom(type) && !AllowedServiceMethods.Contains(method.Name))
                    {
                        return name + " (an entity service read)";
                    }

                    if ((typeof(AdminEntity).IsAssignableFrom(type) || typeof(AdminEntityChildSet).IsAssignableFrom(type))
                        && (DeniedEntityMethods.Contains(method.Name) || method.GetParameters().Any(p => Mentions(p.ParameterType, IsDataPath))))
                    {
                        return name + " (a direct entity read)";
                    }

                    if (type == typeof(AdminKit.Modules.AdminActionRunner))
                    {
                        return name + " (an action run outside AdminMcpWrites)";
                    }

                    if (typeof(IAdminAuditReader).IsAssignableFrom(type))
                    {
                        return name + " (an audit read)";
                    }

                    if (IsAuditWrite(type))
                    {
                        return name + " (an audit write)";
                    }

                    if (type == typeof(AdminEntityWriteResult) && method.Name == "get_" + nameof(AdminEntityWriteResult.AuditAfter))
                    {
                        return name + " (row values before redaction)";
                    }

                    if (IsReflection(type, method.Name))
                    {
                        return name + " (reflection)";
                    }

                    if (IsExpressionCompile(type, method))
                    {
                        return name + " (expression built from a name or a member, or compiled)";
                    }

                    if (IsDynamic(type))
                    {
                        return name + " (dynamic)";
                    }
                }

                // A member lookup (GetMethod, GetRuntimeMethod, GetMember, GetProperty, ...): any method that hands out a
                // member other than a Type, also as an array.
                if (method is MethodInfo lookup && IsMemberLookup(lookup.ReturnType))
                {
                    return name + " (reflection: a member lookup)";
                }

                if (Mentions(method.DeclaringType, IsEf)
                    || (method is MethodInfo m && Mentions(m.ReturnType, IsEf))
                    || method.GetParameters().Any(p => Mentions(p.ParameterType, IsEf))
                    || (method.IsGenericMethod && method.GetGenericArguments().Any(a => Mentions(a, IsEf))))
                {
                    return name + " (EF Core or a DbContext)";
                }

                return null;
            case FieldInfo field:
                return Mentions(field.DeclaringType, IsEf) || Mentions(field.FieldType, IsEf) ? $"{field.DeclaringType?.Name}.{field.Name} (EF Core field)" : null;
            default:
                return null;
        }
    }

    /// <summary>True when <paramref name="type"/>, an element, a generic argument or a delegate signature is a data-path type.</summary>
    public static bool Mentions(Type? type, Func<Type, bool> rule, int depth = 0)
    {
        if (type is null || depth > 6)
        {
            return false;
        }

        if (type.HasElementType)
        {
            return Mentions(type.GetElementType(), rule, depth + 1);
        }

        if (type.IsGenericParameter)
        {
            return false;
        }

        if (rule(type))
        {
            return true;
        }

        if (type.IsGenericType && type.GetGenericArguments().Any(a => Mentions(a, rule, depth + 1)))
        {
            return true;
        }

        if (typeof(Delegate).IsAssignableFrom(type) && type != typeof(Delegate) && type != typeof(MulticastDelegate)
            && type.GetMethod("Invoke") is { } invoke
            && (Mentions(invoke.ReturnType, rule, depth + 1) || invoke.GetParameters().Any(p => Mentions(p.ParameterType, rule, depth + 1))))
        {
            return true;
        }

        return false;
    }

    /// <summary>A type of the row data path: the entity service, the audit reader, a context, a query, a service provider.</summary>
    public static bool IsDataPath(Type type) =>
        IsEf(type) || typeof(IQueryable).IsAssignableFrom(type) || type == typeof(IServiceProvider)
        || typeof(IAdminEntityService).IsAssignableFrom(type) || typeof(IAdminAuditReader).IsAssignableFrom(type)
        || typeof(IAdminAuditLog).IsAssignableFrom(type) || typeof(AdminAuditWriter).IsAssignableFrom(type);

    /// <summary>A type of EF Core, or a <see cref="DbContext"/> (the AdminKit context too).</summary>
    public static bool IsEf(Type type) =>
        typeof(DbContext).IsAssignableFrom(type)
        || type.Namespace?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true
        || type == typeof(Data.AdminDbContextFactory);

    /// <summary>
    /// The audit log (every member) and the audit writer: a tool or a tool-source handler never writes an audit
    /// entry itself, the pipeline does. The writer is internal to the core, so it is matched by name.
    /// </summary>
    private static bool IsAuditWrite(Type type) =>
        typeof(IAdminAuditLog).IsAssignableFrom(type) || type.FullName == "AdminKit.Audit.AdminAuditWriter";

    private static bool IsMemberLookup(Type type)
    {
        var element = type.IsArray ? type.GetElementType()! : type;
        if (element.IsGenericType && element.GetGenericArguments() is [var item])
        {
            element = item;
        }

        return typeof(MemberInfo).IsAssignableFrom(element) && !typeof(Type).IsAssignableFrom(element);
    }

    // Expression trees: Compile, and every factory that takes a member name, a member or a method.
    private static bool IsExpressionCompile(Type type, MethodBase method) =>
        typeof(System.Linq.Expressions.Expression).IsAssignableFrom(type)
        && (method.Name is "Compile" or "CompileToMethod"
            || method.GetParameters().Any(p => p.ParameterType == typeof(string) || typeof(MemberInfo).IsAssignableFrom(p.ParameterType) && p.ParameterType != typeof(Type)));

    private static bool IsReflection(Type type, string name) =>
        type == typeof(Activator)
        || (typeof(Type).IsAssignableFrom(type) && name is nameof(Type.GetConstructor) or nameof(Type.GetConstructors) or nameof(Type.TypeInitializer) or "get_TypeInitializer")
        || (typeof(MethodBase).IsAssignableFrom(type) && name == nameof(MethodBase.Invoke))
        || (typeof(PropertyInfo).IsAssignableFrom(type) && name is nameof(PropertyInfo.GetValue) or nameof(PropertyInfo.SetValue))
        || (typeof(FieldInfo).IsAssignableFrom(type) && name is nameof(FieldInfo.GetValue) or nameof(FieldInfo.SetValue))
        || (typeof(Type).IsAssignableFrom(type) && name is nameof(Type.GetMethod) or nameof(Type.GetMethods) or nameof(Type.InvokeMember))
        || (typeof(Delegate).IsAssignableFrom(type) && name is nameof(Delegate.CreateDelegate) or nameof(Delegate.DynamicInvoke))
        || (typeof(MethodInfo).IsAssignableFrom(type) && name == nameof(MethodInfo.CreateDelegate));

    private static bool IsDynamic(Type type) =>
        type.Namespace?.StartsWith("Microsoft.CSharp.RuntimeBinder", StringComparison.Ordinal) == true
        || (type.IsGenericType ? type.GetGenericTypeDefinition() : type) == typeof(CallSite<>) || type == typeof(CallSite);

    private static IEnumerable<Type> WithNested(Type type) =>
        new[] { type }.Concat(type.GetNestedTypes(All).SelectMany(WithNested));

    private static string Name(Type type) => type.FullName ?? type.Name;

    private static List<MemberInfo> References(MethodBase method, List<BoundaryViolation> violations)
    {
        var found = new List<MemberInfo>();
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return found;
        }

        var typeArgs = method.DeclaringType is { IsGenericType: true } t ? t.GetGenericArguments() : null;
        var methodArgs = method is MethodInfo { IsGenericMethod: true } ? method.GetGenericArguments() : null;
        var position = 0;
        while (position < il.Length)
        {
            short value = il[position++];
            if (value == 0xFE)
            {
                value = unchecked((short)(0xFE00 | il[position++]));
            }

            if (!OpCodesByValue.TryGetValue(value, out var code))
            {
                violations.Add(new BoundaryViolation(Name(method.DeclaringType!), method.Name, $"unknown opcode 0x{value:X}"));
                return found;
            }

            if (Scanned.Contains(code.Value))
            {
                var token = BitConverter.ToInt32(il, position);
                try
                {
                    found.Add(method.Module.ResolveMember(token, typeArgs, methodArgs)!);
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or TypeLoadException or MissingMemberException)
                {
                    violations.Add(new BoundaryViolation(Name(method.DeclaringType!), method.Name, $"unresolved token 0x{token:X8} ({ex.GetType().Name})"));
                }
            }

            position += OperandSize(code, il, position);
        }

        return found;
    }

    private static int OperandSize(OpCode code, byte[] il, int position) => code.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };
}
