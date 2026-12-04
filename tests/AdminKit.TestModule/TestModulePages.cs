using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.TestModule;

/// <summary>The permissions of the test module.</summary>
public static class TestModulePermissions
{
    /// <summary>Not sensitive; granted to the built-in role Admin.</summary>
    public const string Read = "module.read";

    /// <summary>Sensitive.</summary>
    public const string Secret = "module.secret";
}

/// <summary>A page that shows its own type name.</summary>
public abstract class TestModulePage : ComponentBase
{
    /// <inheritdoc />
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "module-page");
        builder.AddContent(2, GetType().Name);
        builder.CloseElement();
    }
}

/// <summary>Needs <see cref="TestModulePermissions.Read"/>.</summary>
[Route("/module/read")]
[AdminPermission(TestModulePermissions.Read)]
public sealed class ModuleReadPage : TestModulePage;

/// <summary>Needs the sensitive <see cref="TestModulePermissions.Secret"/>.</summary>
[Route("/module/secret")]
[AdminPermission(TestModulePermissions.Secret)]
public sealed class ModuleSecretPage : TestModulePage;
