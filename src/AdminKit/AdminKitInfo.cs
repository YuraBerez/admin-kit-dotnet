using System.Reflection;

namespace AdminKit;

/// <summary>Facts about the AdminKit package.</summary>
internal static class AdminKitInfo
{
    /// <summary>The informational version of the AdminKit assembly.</summary>
    public static string Version { get; } =
        typeof(AdminKitInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";
}
