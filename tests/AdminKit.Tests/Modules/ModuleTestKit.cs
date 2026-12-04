using System.Reflection;
using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Tests.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Modules;

/// <summary>A module whose definitions come from a delegate.</summary>
internal sealed class LambdaModule(string id, Action<IAdminModuleBuilder>? configure = null, string displayName = "Test module") : IAdminModule
{
    public int Calls { get; private set; }

    public IAdminModuleBuilder? Builder { get; private set; }

    public string Id => id;

    public string DisplayName => displayName;

    public void Configure(IAdminModuleBuilder builder)
    {
        Calls++;
        Builder = builder;
        configure?.Invoke(builder);
    }
}

/// <summary>A second module type with the same ID as a <see cref="LambdaModule"/> ("shop").</summary>
internal sealed class OtherShopModule : IAdminModule
{
    public string Id => "shop";

    public string DisplayName => "Other shop";

    public void Configure(IAdminModuleBuilder builder)
    {
    }
}

/// <summary>Builds a catalog with the built-in modules and the given modules on a fake page scan.</summary>
internal static class ModuleKit
{
    /// <summary>The assembly that the fake scan treats as the page assembly of the shop pages.</summary>
    public static readonly Assembly Pages = typeof(ShopHomePage).Assembly;

    /// <summary>A second assembly for the fake scan (no pages unless a test gives some).</summary>
    public static readonly Assembly Empty = typeof(FactAttribute).Assembly;

    public static readonly Type[] ShopPages = [typeof(ShopHomePage), typeof(ShopOrdersPage), typeof(ShopNewOrderPage), typeof(ShopOrderPage)];

    /// <summary>The shop module: its pages, a group and a menu item.</summary>
    public static LambdaModule Shop(Action<IAdminModuleBuilder>? more = null) => new("shop", b =>
    {
        b.AddPermission("shop.read", "Read shop data", AdminBuiltInRoles.Admin).AddPages(Pages);
        more?.Invoke(b);
    });

    public static AdminModuleCatalog Build(IEnumerable<IAdminModule> modules, IReadOnlyDictionary<Assembly, Type[]>? pages = null, string? hostApplicationName = null)
    {
        var set = new AdminModuleSet(new ServiceCollection());
        foreach (var module in AdminBuiltInModules.Create())
        {
            set.Add(module, isBuiltIn: true);
        }

        foreach (var module in modules)
        {
            set.Add(module);
        }

        pages ??= new Dictionary<Assembly, Type[]> { [Pages] = ShopPages };
        var adminKit = typeof(AdminModuleCatalog).Assembly;
        return AdminModuleCatalog.Build(
            set.Freeze(),
            hostApplicationName,
            a => a == adminKit ? AdminPageScanner.RoutableComponents(a) : pages.GetValueOrDefault(a, []));
    }

    public static AdminModuleCatalog Build(params IAdminModule[] modules) => Build(modules, null);
}

[Route("/shop")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ShopHomePage : TestPageBase;

[Route("/shop/orders")]
[Route("/shop/orders/{id:int}")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ShopOrdersPage : TestPageBase;

[Route("/shop/orders/new")]
[AdminPermission(EvaluatorKit.Secret)]
public sealed class ShopNewOrderPage : TestPageBase;

/// <summary>Only a route with a parameter: it cannot be a menu item.</summary>
[Route("/shop/order/{id}")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ShopOrderPage : TestPageBase;

/// <summary>The same route as <see cref="ShopOrdersPage"/> after normalization.</summary>
[Route("/SHOP/orders/{key}")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ShopOrderClashPage : TestPageBase;

[Route("/other/page")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class OutsidePrefixPage : TestPageBase;

[Route("/_blazor/page")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class ReservedPathPage : TestPageBase;

[Route("/login")]
[AdminPermission(EvaluatorKit.Read)]
public sealed class LoginClashPage : TestPageBase;

/// <summary>A component without a route.</summary>
public sealed class ShopPart : TestPageBase;
