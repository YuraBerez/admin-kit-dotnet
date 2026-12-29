using System.Reflection;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp;

/// <summary>
/// The public members of the SDK option types that this version of AdminKit knows (ADR-0024, amendment
/// "package skeleton"). The range of the SDK is <c>[2.4.1, 3.0.0)</c>, so a host can run a newer 2.x than
/// the one AdminKit was tested on. At map time AdminKit compares the members of the running SDK with
/// these lists: an unknown member whose type can carry host code stops the start; an unknown plain value
/// member gives a warning.
/// </summary>
internal static class AdminMcpSdkMembers
{
    /// <summary>The known members of <see cref="McpServerOptions"/>; the isolation resets, checks or ignores each one.</summary>
    public static readonly IReadOnlySet<string> ServerOptions = new HashSet<string>(StringComparer.Ordinal)
    {
        "ServerInfo", "Capabilities", "ProtocolVersion", "InitializationTimeout", "ServerInstructions", "ScopeRequests",
        "KnownClientInfo", "KnownClientCapabilities", "Handlers", "Filters", "ToolCollection", "ResourceCollection",
        "PromptCollection", "MaxSamplingOutputTokens", "RequestHandlers",
    };

    /// <summary>The known members of <see cref="HttpServerTransportOptions"/>.</summary>
    public static readonly IReadOnlySet<string> TransportOptions = new HashSet<string>(StringComparer.Ordinal)
    {
        "ConfigureSessionOptions", "RunSessionHandler", "SessionMode", "Stateless", "EnableLegacySse", "EventStreamStore",
        "SessionMigrationHandler", "PerSessionExecutionContext", "IdleTimeout", "MaxIdleSessionCount", "TimeProvider",
    };

    private static readonly HashSet<Type> PlainTypes =
    [
        typeof(string), typeof(decimal), typeof(TimeSpan), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly),
        typeof(TimeOnly), typeof(Guid), typeof(Uri), typeof(Version),
    ];

    /// <summary>The public instance properties, fields and events of <paramref name="type"/> (the pin query of the tests).</summary>
    public static IEnumerable<MemberInfo> PublicMembers(Type type) =>
        type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m is PropertyInfo or FieldInfo or EventInfo);

    /// <summary>
    /// The unknown members of <paramref name="type"/>: <c>Code</c> for a member whose type can carry host code
    /// (a delegate or an event, an interface or an abstract type, a container type with such members, or a
    /// collection of these), <c>Plain</c> for a plain value member.
    /// </summary>
    public static (IReadOnlyList<string> Code, IReadOnlyList<string> Plain) Unknown(Type type, IReadOnlySet<string> known)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(known);
        var code = new List<string>();
        var plain = new List<string>();
        foreach (var member in PublicMembers(type).Where(m => !known.Contains(m.Name)))
        {
            var memberType = member switch
            {
                PropertyInfo p => p.PropertyType,
                FieldInfo f => f.FieldType,
                _ => null,
            };
            (memberType is not null && IsPlain(memberType, depth: 0) ? plain : code).Add(member.Name);
        }

        return (code, plain);
    }

    /// <summary>The informational version of the running SDK.</summary>
    public static string SdkVersion(Type type) =>
        type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? type.Assembly.GetName().Version?.ToString()
        ?? "unknown";

    /// <summary>
    /// True for a type that cannot carry host code: a primitive, an enum, a plain BCL value, a nullable or a
    /// collection of these, or a sealed concrete record of these (depth-limited). Anything else counts as code.
    /// </summary>
    internal static bool IsPlain(Type type, int depth)
    {
        if (depth > 3)
        {
            return false;
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return IsPlain(underlying, depth);
        }

        if (type.IsPrimitive || type.IsEnum || PlainTypes.Contains(type))
        {
            return true;
        }

        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return false;
        }

        if (type.IsArray)
        {
            return IsPlain(type.GetElementType()!, depth + 1);
        }

        if (type.IsGenericType && type.Namespace == "System.Collections.Generic")
        {
            return type.GetGenericArguments().All(a => IsPlain(a, depth + 1));
        }

        if (type.IsInterface || type.IsAbstract || !type.IsSealed && !type.IsValueType)
        {
            return false;
        }

        // A sealed data type: plain when every public instance member is plain and it has no event.
        var members = type.GetMembers(BindingFlags.Public | BindingFlags.Instance).Where(m => m is PropertyInfo or FieldInfo or EventInfo).ToList();
        return members.All(m => m switch
        {
            PropertyInfo p => p.GetIndexParameters().Length == 0 && IsPlain(p.PropertyType, depth + 1),
            FieldInfo f => IsPlain(f.FieldType, depth + 1),
            _ => false,
        });
    }
}
