namespace AdminKit.ToolSources;

/// <summary>
/// A package's tools for the MCP endpoint, as data and handlers (ADR-0024, amendment "Tool sources and flag
/// tools"). The contract is internal to the packages that the core shares its internals with, and it holds no
/// MCP SDK type: <c>AdminKit.Mcp</c> turns each definition into an SDK tool, and a package that has no reference
/// to <c>AdminKit.Mcp</c> can still offer tools. A package registers one source with
/// <c>TryAddEnumerable(ServiceDescriptor.Singleton&lt;IAdminMcpToolSource, ...&gt;())</c>.
/// </summary>
internal interface IAdminMcpToolSource
{
    /// <summary>The tools of the source.</summary>
    IReadOnlyList<AdminMcpToolDefinition> Tools { get; }
}

/// <summary>What a tool does.</summary>
internal enum AdminMcpToolAccess
{
    /// <summary>A read.</summary>
    Read = 1,

    /// <summary>A change (write limit, read-only refusal, database re-check, host opt-in of its group).</summary>
    Write = 2,
}

/// <summary>The JSON type of an argument.</summary>
internal enum AdminMcpParameterType
{
    /// <summary>A JSON string.</summary>
    String = 1,

    /// <summary>A JSON boolean.</summary>
    Boolean = 2,

    /// <summary>A JSON integer that fits an <see cref="int"/>.</summary>
    Integer = 3,
}

/// <summary>The unit of the length of a string argument.</summary>
internal enum AdminMcpLengthUnit
{
    /// <summary>UTF-16 code units (<see cref="string.Length"/>).</summary>
    Utf16CodeUnits = 1,

    /// <summary>UTF-8 bytes.</summary>
    Utf8Bytes = 2,
}

/// <summary>One argument of a tool. Every argument is checked before the handler runs.</summary>
/// <param name="Name">The snake case name.</param>
/// <param name="Type">The JSON type.</param>
/// <param name="Description">The text for the model.</param>
/// <param name="Required">True when the call must have it. An optional argument is left out, never null.</param>
internal sealed record AdminMcpToolParameter(string Name, AdminMcpParameterType Type, string Description, bool Required = true)
{
    /// <summary>The fewest characters or bytes of a string, or null.</summary>
    public int? MinLength { get; init; }

    /// <summary>The most characters or bytes of a string, or null.</summary>
    public int? MaxLength { get; init; }

    /// <summary>The unit of <see cref="MinLength"/> and <see cref="MaxLength"/>.</summary>
    public AdminMcpLengthUnit LengthUnit { get; init; } = AdminMcpLengthUnit.Utf16CodeUnits;

    /// <summary>The smallest integer, or null.</summary>
    public int? Minimum { get; init; }

    /// <summary>The largest integer, or null.</summary>
    public int? Maximum { get; init; }
}

/// <summary>
/// One tool of a source. The handler gets arguments that the adapter already checked against
/// <see cref="Parameters"/>, and returns an object of <see cref="DataType"/>; it never builds the result
/// envelope and never throws a refusal type. A business outcome (a conflict, an invalid value) is data.
/// </summary>
/// <param name="Name">The tool name (snake case).</param>
/// <param name="Description">The description, without the injection notice (the adapter adds it).</param>
/// <param name="Access">Read or write.</param>
/// <param name="Group">A stable group name. The adapter maps the group of a write tool to the opt-in of the host; a write tool of an unknown group is never listed and never runs.</param>
/// <param name="Permission">The permission that the tool needs. A tool is hidden for an admin without it.</param>
/// <param name="Parameters">The arguments.</param>
/// <param name="DataType">The type of the <c>data</c> of the result; the output schema is made from it.</param>
/// <param name="Handler">The handler. Use a static method group, so the architecture test can scan it.</param>
internal sealed record AdminMcpToolDefinition(
    string Name,
    string Description,
    AdminMcpToolAccess Access,
    string Group,
    string Permission,
    IReadOnlyList<AdminMcpToolParameter> Parameters,
    Type DataType,
    Func<AdminMcpToolCall, CancellationToken, Task<object>> Handler);

/// <summary>The call of a source tool: the request services and the checked arguments.</summary>
internal sealed class AdminMcpToolCall
{
    private readonly IReadOnlyDictionary<string, object> _arguments;

    /// <summary>A call with <paramref name="arguments"/> (string, bool and int values, by name).</summary>
    public AdminMcpToolCall(IServiceProvider services, IReadOnlyDictionary<string, object> arguments)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        _arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
    }

    /// <summary>The services of the request scope.</summary>
    public IServiceProvider Services { get; }

    /// <summary>True when the call has the argument.</summary>
    public bool Has(string name) => _arguments.ContainsKey(name);

    /// <summary>A string argument.</summary>
    public string GetString(string name) => (string)_arguments[name];

    /// <summary>A boolean argument, or <paramref name="fallback"/> when the call has none.</summary>
    public bool GetBool(string name, bool fallback = false) => _arguments.TryGetValue(name, out var v) ? (bool)v : fallback;

    /// <summary>An integer argument.</summary>
    public int GetInt(string name) => (int)_arguments[name];

    /// <summary>An integer argument, or <paramref name="fallback"/> when the call has none.</summary>
    public int GetInt(string name, int fallback) => _arguments.TryGetValue(name, out var v) ? (int)v : fallback;

    /// <summary>A string argument, or null when the call has none.</summary>
    public string? GetStringOrNull(string name) => _arguments.TryGetValue(name, out var v) ? (string)v : null;
}
