using System.Text.RegularExpressions;

namespace AdminKit.Authorization;

/// <summary>The name rules of a permission: <c>&lt;module&gt;[.&lt;scope&gt;].&lt;action&gt;</c> (ADR-0005).</summary>
internal static partial class AdminPermissionName
{
    public const int MaxLength = 100;

    public const string Rule = "two or three lowercase segments separated by '.', each starts with a letter and has only a-z, 0-9 and '_', at most 100 characters";

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*){1,2}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();

    public static bool IsValid(string? name) => name is { Length: > 0 and <= MaxLength } && Pattern().IsMatch(name);

    /// <summary>The first segment, the module ID.</summary>
    public static string ModuleOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? name : name[..dot];
    }
}
