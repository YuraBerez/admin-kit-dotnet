using System.Collections.Frozen;

namespace AdminKit.Modules;

/// <summary>
/// IDs that a host module cannot use as its module ID or menu group ID: the built-in module IDs,
/// the core group <c>admin</c>, the audit action prefixes without a module and the first segment of
/// every <c>AdminKit</c> page route that the module ID rule can match. A unit test compares the list
/// with the routes of the <c>AdminKit</c> assembly, so a new built-in page cannot be forgotten.
/// The list is fixed in 1.0.0 and does not grow in 1.x (ADR-0020). A built-in module that 1.x adds
/// takes an ID in the reserved prefix <see cref="Prefix"/> instead. The first segment of a permission
/// name and the module part of a widget ID equal the module ID, so these rules cover them too.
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

    /// <summary>The start error for a reserved ID of kind <paramref name="kind"/> (module ID or menu group ID).</summary>
    public static string Message(string owner, string kind, string id) =>
        $"{owner}: the {kind} '{id}' is reserved by AdminKit: it is the ID of a built-in module or admin route, or it starts with the reserved prefix '{Prefix}_'. "
        + "Permission names and widget IDs of a module start with its module ID, so they follow the same rule. Rename the module (and its permissions, menu groups and routes) to an ID that is not reserved, for example 'support'.";

    public static FrozenSet<string> All { get; } = new[]
    {
        // Built-in modules.
        "roles", "admins", "settings", "audit", "users", "entities", "system",

        // Core group and audit prefixes without a module.
        AdminGroup, "auth", "setup",

        // First route segments of AdminKit pages.
        "login", "logout", "invite", "profile", "dashboard",
    }.ToFrozenSet(StringComparer.Ordinal);
}
