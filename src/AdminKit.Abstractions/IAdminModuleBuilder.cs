using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit;

/// <summary>
/// Records the definitions of one module. Only AdminKit implements it; it is not for
/// implementation, so a new member is not a breaking change. A null argument throws at once; every
/// other rule (names, duplicates, routes) is checked when the host starts, and all problems are
/// reported together. A call after <see cref="IAdminModule.Configure"/> returned throws
/// <see cref="InvalidOperationException"/>.
/// </summary>
public interface IAdminModuleBuilder
{
    /// <summary>The ID of the module.</summary>
    string ModuleId { get; }

    /// <summary>The host's services. The module adds its own services here.</summary>
    IServiceCollection Services { get; }

    /// <summary>
    /// Makes the titles and descriptions of this module keys of
    /// <c>IStringLocalizer&lt;TResources&gt;</c>. Without this call they show as they are. A key
    /// that is not in the resources shows as it is.
    /// </summary>
    /// <typeparam name="TResources">The marker type of the module's resources.</typeparam>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder UseStrings<TResources>();

    /// <summary>Registers a permission.</summary>
    /// <param name="name"><c>&lt;module id&gt;[.&lt;scope&gt;].&lt;action&gt;</c>, for example <c>support.tickets.read</c>.</param>
    /// <param name="description">A key of the module strings or a plain text; shown in the role editor.</param>
    /// <param name="grantTo">The built-in roles that get it. SuperAdmin gets every permission.</param>
    /// <param name="sensitive">True when it needs a session that passed a multi-factor step.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddPermission(string name, string description, AdminBuiltInRoles grantTo, bool sensitive = false);

    /// <summary>
    /// Adds the routable components of <paramref name="assembly"/> to the admin router. The
    /// assembly holds admin pages only: every routable component needs <c>[AdminPermission]</c>,
    /// and every route is <c>/&lt;module id&gt;</c> or starts with <c>/&lt;module id&gt;/</c>. The
    /// host application assembly is rejected.
    /// </summary>
    /// <param name="assembly">An assembly with the admin pages of this module.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddPages(Assembly assembly);

    /// <summary>Adds a menu group. Items of any module can join it.</summary>
    /// <param name="id"><c>&lt;module id&gt;</c> or <c>&lt;module id&gt;.&lt;name&gt;</c>.</param>
    /// <param name="title">A key of the module strings or a plain text.</param>
    /// <param name="icon">SVG markup or path data (for example a MudBlazor icon constant); from code, never from data.</param>
    /// <param name="order">The position of the group; lower first.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddMenuGroup(string id, string title, string? icon = null, int order = 0);

    /// <summary>
    /// Adds a menu entry for a page of this module. The link is the first route of the page without
    /// parameters; the menu shows the entry only when the admin may open the page.
    /// </summary>
    /// <typeparam name="TPage">A routable page in a page assembly of this module.</typeparam>
    /// <param name="title">A key of the module strings or a plain text.</param>
    /// <param name="group">A registered menu group ID, or null for the top level.</param>
    /// <param name="icon">SVG markup or path data; from code, never from data.</param>
    /// <param name="order">The position in its group; lower first.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddMenuItem<TPage>(string title, string? group = null, string? icon = null, int order = 0)
        where TPage : IComponent;

    /// <summary>
    /// Adds a tab to the user detail page. The tab shows only when the admin has
    /// <paramref name="permission"/>; without it the tab is not rendered at all. The tab component is
    /// created only when its tab is selected, and an exception in it shows a general error text in
    /// the tab only.
    /// </summary>
    /// <typeparam name="TComponent">
    /// A component that is not abstract and has no route, with a public <c>[Parameter]</c> property
    /// <c>User</c> of type <see cref="AdminUserRef"/>. A component is a tab once per user type: it
    /// can be registered for several user types, but a registration for every user type (null) is
    /// its only one.
    /// </typeparam>
    /// <param name="title">A key of the module strings or a plain text; not empty.</param>
    /// <param name="permission">A registered permission (of any module).</param>
    /// <param name="userType">The user type key (<c>^[a-z][a-z0-9_]*$</c>), or null for every user type.</param>
    /// <param name="order">The position of the tab; lower first.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission, string? userType = null, int order = 0)
        where TComponent : IComponent;

    /// <summary>
    /// Adds a widget to the dashboard. The widget shows only when the admin has
    /// <paramref name="permission"/>; without it the widget is not rendered at all. An exception in
    /// the widget shows a general error text in that widget only; the other widgets render.
    /// </summary>
    /// <typeparam name="TComponent">A component that is not abstract and has no route. A component is a widget once.</typeparam>
    /// <param name="title">A key of the module strings or a plain text; not empty.</param>
    /// <param name="permission">A registered permission (of any module).</param>
    /// <param name="order">The position of the widget; lower first.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission, int order = 0)
        where TComponent : IComponent;

    /// <summary>
    /// Adds a widget with a stable key to the dashboard. The full widget ID is
    /// <c>&lt;module id&gt;.&lt;key&gt;</c>. A host sets <c>Enabled</c>, <c>Order</c>, <c>Width</c> and
    /// parameters for this ID with <c>o.Dashboard.Widget</c>, so use this overload for any widget
    /// that a host can configure: the key does not change when the module registers another widget
    /// before this one. The rules of <see cref="AddDashboardWidget{TComponent}(string, string, int)"/>
    /// apply. It has its own name because the analyzer rules RS0026 and RS0027 do not allow another
    /// overload of <c>AddDashboardWidget</c> that has more parameters.
    /// </summary>
    /// <typeparam name="TComponent">A component that is not abstract and has no route. A component is a widget once.</typeparam>
    /// <param name="key">The key: <c>^[a-z][a-z0-9_.-]*$</c>, unique in the module.</param>
    /// <param name="title">A key of the module strings or a plain text; not empty.</param>
    /// <param name="permission">A registered permission (of any module).</param>
    /// <param name="order">The position of the widget; lower first.</param>
    /// <param name="width">The width of the widget in the dashboard grid.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddKeyedDashboardWidget<TComponent>(string key, string title, string permission, int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds)
        where TComponent : IComponent;

    /// <summary>
    /// Adds an action on a target. The action bar shows it to an admin who has its permission; the
    /// action runner checks the permission again against the database for every target, refuses a
    /// run outside <see cref="AdminActionDefinition{TTarget}.Scope"/>, refuses a selection of more
    /// than 100 targets, and audits each target with its result.
    /// </summary>
    /// <typeparam name="TTarget">
    /// The target type: <see cref="AdminUserRef"/> (app users), or <see cref="AdminEntityRef"/> (rows
    /// of a host entity; set <see cref="AdminActionDefinition{TTarget}.EntityKey"/>). Another type
    /// stops the start.
    /// </typeparam>
    /// <param name="action">The action.</param>
    /// <returns>This builder.</returns>
    IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action)
        where TTarget : notnull;

    /// <summary>
    /// Lets the admin pages load images from <paramref name="origin"/>: it is added to the
    /// <c>img-src</c> directive of the Content Security Policy of the admin pages. Use it for a
    /// module that shows images from another origin (for example a public file store). It is
    /// recorded once for each distinct origin.
    /// </summary>
    /// <param name="origin">
    /// An origin only: <c>https://host[:port]</c> (or <c>http://</c> for a loopback host). The host has
    /// letters, digits, dots and hyphens, or is a bracketed IPv6 address. A path, a query, user
    /// information, a wildcard, a quote, a semicolon, a comma or a space is refused.
    /// </param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException"><paramref name="origin"/> is not an origin.</exception>
    /// <remarks>
    /// This is a default interface member, so a type that implements the interface compiles without
    /// it. AdminKit implements it; the default body is never run by AdminKit.
    /// </remarks>
    IAdminModuleBuilder AddImageSource(string origin) =>
        throw new NotSupportedException("This IAdminModuleBuilder does not support AddImageSource.");
}
