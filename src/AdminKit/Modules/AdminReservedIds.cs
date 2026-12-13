using System.Collections.Frozen;

namespace AdminKit.Modules;

/// <summary>
/// IDs that a host module cannot use as its module ID or menu group ID: the built-in module IDs,
/// the core group <c>admin</c>, the audit action prefixes without a module and the first segment of
/// every <c>AdminKit</c> page route that the module ID rule can match. A unit test compares the list
/// with the routes of the <c>AdminKit</c> assembly, so a new built-in page cannot be forgotten.
/// </summary>
internal static class AdminReservedIds
{
    /// <summary>The core menu group (Administration), registered by AdminKit itself.</summary>
    public const string AdminGroup = "admin";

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
