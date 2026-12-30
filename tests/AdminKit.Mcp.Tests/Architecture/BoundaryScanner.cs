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
    /// <summary>The methods of <see cref="IAdminEntityService"/> that a tool may call: the writes and the scope guard.</summary>
    public static readonly IReadOnlySet<string> AllowedServiceMethods = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IAdminEntityService.CreateAsync),
        nameof(IAdminEntityService.UpdateAsync),
        nameof(IAdminEntityService.DeleteAsync),
        nameof(IAdminEntityService.RestoreAsync),
        nameof(IAdminEntityService.InScopeAsync),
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
        OpCodes.Ldtoken.Value, OpCodes.Jmp.Value,
    ];

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The violations of <paramref name="roots"/> and their nested types. A call into another method of
    /// <paramref name="follow"/> (an assembly) outside <paramref name="trusted"/> namespaces is scanned too.
    /// </summary>
    public static IReadOnlyList<BoundaryViolation> Scan(IEnumerable<Type> roots, Assembly? follow = null, params string[] trusted)
    {
        var violations = new List<BoundaryViolation>();
        var seen = new HashSet<MethodBase>();
        var queue = new Queue<MethodBase>();
        foreach (var type in roots.SelectMany(WithNested).Distinct())
        {
            foreach (var method in type.GetMethods(All).Cast<MethodBase>().Concat(type.GetConstructors(All)))
            {
                if (seen.Add(method))
                {
                    queue.Enqueue(method);
                }
            }
        }

        while (queue.TryDequeue(out var method))
        {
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

                if (follow is not null && reference is MethodBase callee && callee.DeclaringType is { } t && t.Assembly == follow
                    && !trusted.Any(n => t.Namespace?.StartsWith(n, StringComparison.Ordinal) == true))
                {
                    var definition = callee is MethodInfo { IsGenericMethod: true } g ? g.GetGenericMethodDefinition() : callee;
                    if (seen.Add(definition))
                    {
                        queue.Enqueue(definition);
                    }
                }
            }
        }

        return violations;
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

                    if (typeof(IAdminAuditReader).IsAssignableFrom(type))
                    {
                        return name + " (an audit read)";
                    }

                    if (type == typeof(AdminEntityWriteResult) && method.Name == "get_" + nameof(AdminEntityWriteResult.AuditAfter))
                    {
                        return name + " (row values before redaction)";
                    }

                    if (IsReflection(type, method.Name))
                    {
                        return name + " (reflection)";
                    }

                    if (IsDynamic(type))
                    {
                        return name + " (dynamic)";
                    }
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
        || typeof(IAdminEntityService).IsAssignableFrom(type) || typeof(IAdminAuditReader).IsAssignableFrom(type);

    /// <summary>A type of EF Core, or a <see cref="DbContext"/> (the AdminKit context too).</summary>
    public static bool IsEf(Type type) =>
        typeof(DbContext).IsAssignableFrom(type)
        || type.Namespace?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true
        || type == typeof(Data.AdminDbContextFactory);

    private static bool IsReflection(Type type, string name) =>
        (typeof(MethodBase).IsAssignableFrom(type) && name == nameof(MethodBase.Invoke))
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
