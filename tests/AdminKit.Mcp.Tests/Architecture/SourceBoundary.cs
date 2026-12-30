using System.Reflection;
using AdminKit.FeatureFlags;

namespace AdminKit.Mcp.Tests.Architecture;

/// <summary>
/// The exact methods that the scan of a flag tool does not enter: the audited path of the flags service. Each is found
/// by its full signature, so a page overload, <c>BeforeWrite</c> and every other method of the service stay scanned.
/// </summary>
internal static class SourceBoundary
{
    public static IReadOnlyCollection<MethodBase> TrustedFlagsMethods { get; } =
    [
        Method("ListAsync", typeof(CancellationToken)),
        Method("SetAsync", typeof(string), typeof(string), typeof(int?), typeof(string), typeof(bool), typeof(bool), typeof(CancellationToken)),
        Method("ResetAsync", typeof(string), typeof(int?), typeof(string), typeof(bool), typeof(bool), typeof(CancellationToken)),
    ];

    private static MethodInfo Method(string name, params Type[] parameters) =>
        typeof(FlagsService).GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, parameters, null)
        ?? throw new InvalidOperationException($"FlagsService.{name} with this signature was not found.");
}
