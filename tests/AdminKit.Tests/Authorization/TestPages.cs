using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace AdminKit.Tests.Authorization;

/// <summary>Routable test components with each access rule. The registry tests scan this assembly.</summary>
public abstract class TestPageBase : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "test-page");
        builder.AddContent(2, GetType().Name);
        builder.CloseElement();
    }
}

[Route("/t/read")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ReadPage : TestPageBase;

[Route("/t/secret")]
[AdminPermission(EvaluatorKit.Secret)]
public sealed class SecretPage : TestPageBase;

[Route("/t/none")]
public sealed class NoRulePage : TestPageBase;

[Route("/t/both")]
[AdminPermission(EvaluatorKit.Read)]
[AdminAnyAdmin]
public sealed class TwoRulesPage : TestPageBase;

[Route("/t/unknown")]
[AdminPermission("test.unknown")]
public sealed class UnknownPermissionPage : TestPageBase;

[Route("/t/any")]
[AdminAnyAdmin]
public sealed class ModuleAnyAdminPage : TestPageBase;

[Route("/t/anonymous")]
[AllowAnonymous]
public sealed class ModuleAnonymousPage : TestPageBase;

[Route("/t/authorize")]
[Authorize(Roles = "Admin")]
public sealed class HostAuthorizePage : TestPageBase;

[Route("/t/mixed")]
[AdminPermission(EvaluatorKit.Read)]
[Authorize(Roles = "Admin")]
public sealed class MixedAuthorizePage : TestPageBase;

/// <summary>A base class that opens every page that derives from it.</summary>
[AllowAnonymous]
public abstract class AnonymousBasePage : TestPageBase;

[Route("/t/inherited-anonymous")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class InheritedAnonymousPage : AnonymousBasePage;
