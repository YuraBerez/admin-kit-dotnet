using System.Reflection;
using AdminKit.Authorization;

namespace AdminKit.Hosting;

/// <summary>
/// Test hook: the test host registers it to add a page assembly and its permissions, as a module
/// will with #7. Not used in production code.
/// </summary>
internal sealed class AdminKitTestModule(Assembly pageAssembly, IReadOnlyList<AdminPermissionDefinition> permissions)
{
    public Assembly PageAssembly { get; } = pageAssembly;

    public IReadOnlyList<AdminPermissionDefinition> Permissions { get; } = permissions;
}
