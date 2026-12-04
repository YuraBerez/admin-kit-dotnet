using AdminKit.Modules;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;

namespace AdminKit.Tests.Shell;

/// <summary>A catalog with the module <c>test</c>: the permissions of <see cref="EvaluatorKit"/> and the given slots.</summary>
internal static class SlotKit
{
    public static AdminModuleCatalog Catalog(Action<IAdminModuleBuilder> configure)
    {
        var catalog = ModuleKit.Build(new LambdaModule("test", b =>
        {
            foreach (var permission in EvaluatorKit.TestPermissions)
            {
                b.AddPermission(permission.Name, permission.Description, permission.GrantTo, permission.Sensitive);
            }

            configure(b);
        }));
        Assert.Empty(catalog.Errors);
        return catalog;
    }
}
