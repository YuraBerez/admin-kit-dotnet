using System.Collections.Frozen;
using System.Reflection;

namespace AdminKit.Modules;

/// <summary>
/// IDs that a host module cannot use as its module ID or menu group ID: the built-in module IDs,
/// the core group <c>admin</c>, the audit action prefixes without a module and the first segment of
/// every <c>AdminKit</c> page route that the module ID rule can match. A unit test compares the list
/// with the routes of the <c>AdminKit</c> assembly, so a new built-in page cannot be forgotten.
/// The list is fixed in 1.0.0 and does not grow in 1.x (ADR-0020). A built-in module that 1.x adds
/// takes an ID in the reserved prefix <see cref="Prefix"/> instead. The first segment of a permission
/// name and the module part of a widget ID equal the module ID, so these rules cover them too.
/// The module IDs of the optional AdminKit packages (<c>files</c>, <c>flags</c>, <c>billing</c>) are in the
/// list; the packages AdminKit.Quiz, AdminKit.Challenges and AdminKit.Mcp own <c>adminkit_quiz</c>, <c>adminkit_challenges</c> and <c>adminkit_mcp</c>, IDs inside the reserved prefix that is not
/// in the list. A module of such a package keeps its own ID: <see cref="IsOwnPackageId"/> checks the assembly of
/// the module type, which a host cannot set by a flag.
/// </summary>
internal static class AdminReservedIds
{
    /// <summary>The core menu group (Administration), registered by AdminKit itself.</summary>
    public const string AdminGroup = "admin";

    /// <summary>The prefix for the module IDs of future built-in modules: <c>adminkit</c> or <c>adminkit_*</c>.</summary>
    public const string Prefix = "adminkit";

    /// <summary>Whether <paramref name="id"/> is in the list or in the reserved prefix.</summary>
    public static bool IsReserved(string id) =>
        All.Contains(id)
        || string.Equals(id, Prefix, StringComparison.Ordinal)
        || id.StartsWith(Prefix + "_", StringComparison.Ordinal);

    /// <summary>The module ID of each optional AdminKit package, and the assembly that owns it.</summary>
    private static readonly FrozenDictionary<string, string> PackageOwners = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["files"] = "AdminKit.Files",
        ["flags"] = "AdminKit.FeatureFlags",
        ["billing"] = "AdminKit.StoreBilling",

        // A 1.x package takes an ID in the reserved prefix; the list above does not grow (ADR-0020).
        ["adminkit_quiz"] = "AdminKit.Quiz",
        ["adminkit_challenges"] = "AdminKit.Challenges",
        ["adminkit_mcp"] = "AdminKit.Mcp",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="id"/> is the ID of an optional AdminKit package and <paramref name="moduleType"/> comes
    /// from that package assembly (same simple name and same public key token as the <c>AdminKit</c> assembly).
    /// </summary>
    public static bool IsOwnPackageId(Type moduleType, string id) =>
        PackageOwners.TryGetValue(id, out var owner) && IsAssemblyOf(moduleType.Assembly, owner);

    /// <summary>The package that owns <paramref name="id"/>, or null when it is not a package ID.</summary>
    public static string? PackageOf(string id) => PackageOwners.GetValueOrDefault(id);

    private static bool IsAssemblyOf(Assembly assembly, string name)
    {
        var own = assembly.GetName();
        var core = typeof(AdminReservedIds).Assembly.GetName();
        return string.Equals(own.Name, name, StringComparison.Ordinal)
            && (own.GetPublicKeyToken() ?? []).AsSpan().SequenceEqual(core.GetPublicKeyToken() ?? []);
    }

    /// <summary>The start error for a reserved ID of kind <paramref name="kind"/> (module ID or menu group ID).</summary>
    public static string Message(string owner, string kind, string id) =>
        PackageOf(id) is { } package
            ? $"{owner}: the {kind} '{id}' belongs to the AdminKit package {package}, so a host module cannot use it, even when the package is not added. "
              + "Permission names and widget IDs of a module start with its module ID, so they follow the same rule. Rename the module (and its permissions, menu groups and routes) to an ID that is not reserved, for example 'support'."
            : $"{owner}: the {kind} '{id}' is reserved by AdminKit: it is the ID of a built-in module or admin route, or it starts with the reserved prefix '{Prefix}_'. "
        + "Permission names and widget IDs of a module start with its module ID, so they follow the same rule. Rename the module (and its permissions, menu groups and routes) to an ID that is not reserved, for example 'support'.";

    public static FrozenSet<string> All { get; } = new[]
    {
        // Built-in modules.
        "roles", "admins", "settings", "audit", "users", "entities", "system",

        // Module IDs of the optional AdminKit packages (AdminKit.Files, AdminKit.FeatureFlags, AdminKit.StoreBilling).
        "files", "flags", "billing",

        // Core group and audit prefixes without a module.
        AdminGroup, "auth", "setup",

        // First route segments of AdminKit pages.
        "login", "logout", "invite", "profile", "dashboard",
    }.ToFrozenSet(StringComparer.Ordinal);
}
