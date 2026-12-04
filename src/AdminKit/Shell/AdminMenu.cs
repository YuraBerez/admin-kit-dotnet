using AdminKit.Modules;
using MudBlazor;

namespace AdminKit.Shell;

/// <summary>A menu entry. <paramref name="Title"/> is a key of <see cref="Strings"/>; a text that is not a key shows as it is.</summary>
/// <param name="Title">The resource key of the text.</param>
/// <param name="Href">The link, relative to the admin prefix (<c>""</c> is the prefix root).</param>
/// <param name="Icon">The icon (SVG path data), or null.</param>
/// <param name="Page">The page of the link; the menu shows the entry only when the admin may open it. Null for a link with a <see cref="Permission"/>.</param>
/// <param name="Group">The group ID (or, without a group definition, its title key); <see langword="null"/> for the top level.</param>
/// <param name="Order">The position in its group.</param>
internal sealed record AdminMenuItem(string Title, string Href, string? Icon, Type? Page, string? Group = null, int Order = 0)
{
    /// <summary>For a link without a page: the permission that shows it.</summary>
    public string? Permission { get; init; }

    /// <summary>The resource type of <see cref="Title"/>; null shows the title as it is.</summary>
    public Type? Strings { get; init; } = typeof(AdminKitStrings);

    /// <summary>The registration position of the module: the last sort key.</summary>
    public int ModuleOrder { get; init; }
}

/// <summary>A group of menu entries; <see cref="Title"/> is <see langword="null"/> for the top level.</summary>
internal sealed record AdminMenuGroup(string? Title, IReadOnlyList<AdminMenuItem> Items)
{
    /// <summary>The resource type of <see cref="Title"/>; null shows the title as it is.</summary>
    public Type? Strings { get; init; } = typeof(AdminKitStrings);

    public string? Icon { get; init; }
}

/// <summary>
/// The internal menu registry, built from the module catalog. Top-level entries come first, then
/// the groups by their order, title and module order; inside a group by order, title and module
/// order. <see cref="AdminNavMenu"/> hides an entry whose page the admin may not open.
/// </summary>
internal sealed class AdminMenu
{
    private static readonly AdminMenuItem DashboardItem = new("Dashboard", string.Empty, Icons.Material.Outlined.Dashboard, typeof(Dashboard));

    /// <param name="items">The entries.</param>
    /// <param name="groups">
    /// The group definitions with their module order. An item whose group has no definition makes a
    /// group with the group key as its title, ordered by its lowest item order.
    /// </param>
    public AdminMenu(IEnumerable<AdminMenuItem> items, IEnumerable<(AdminMenuGroupDefinition Group, Type? Strings, int ModuleOrder)>? groups = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var definitions = (groups ?? []).ToDictionary(g => g.Group.Id, StringComparer.Ordinal);
        Groups = items
            .GroupBy(i => i.Group, StringComparer.Ordinal)
            .Select(g =>
            {
                var sorted = g.OrderBy(i => i.Order).ThenBy(i => i.Title, StringComparer.Ordinal).ThenBy(i => i.ModuleOrder).ToList();
                if (g.Key is null)
                {
                    return new SortedGroup(new AdminMenuGroup(null, sorted), true, 0, 0);
                }

                return definitions.TryGetValue(g.Key, out var d)
                    ? new SortedGroup(new AdminMenuGroup(d.Group.Title, sorted) { Strings = d.Strings, Icon = d.Group.Icon }, false, d.Group.Order, d.ModuleOrder)
                    : new SortedGroup(new AdminMenuGroup(g.Key, sorted), false, g.Min(i => i.Order), 0);
            })
            .OrderBy(g => !g.Top)
            .ThenBy(g => g.Order)
            .ThenBy(g => g.Group.Title, StringComparer.Ordinal)
            .ThenBy(g => g.ModuleOrder)
            .Select(g => g.Group)
            .ToList();
    }

    public IReadOnlyList<AdminMenuGroup> Groups { get; }

    /// <summary>The dashboard and the menu entries of every module.</summary>
    public static AdminMenu Create(AdminModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var items = catalog.MenuItems.Select(e => new AdminMenuItem(e.Item.Title, e.Href, e.Item.Icon, e.Item.Page, e.Item.Group, e.Item.Order)
        {
            Strings = e.Module.Strings,
            ModuleOrder = e.Module.Order,
        });
        var links = catalog.MenuLinks.Select(l => new AdminMenuItem(l.Link.Title, l.Link.Href, l.Link.Icon, null, l.Link.Group, l.Link.Order)
        {
            Strings = l.Link.Strings,
            ModuleOrder = l.Module.Order,
            Permission = l.Link.Permission,
        });
        var groups = catalog.MenuGroups.Select(g => g.ModuleId is null
            ? (g, (Type?)typeof(AdminKitStrings), -1)
            : (g, catalog.Find(g.ModuleId)?.Strings, catalog.Find(g.ModuleId)?.Order ?? 0));
        return new AdminMenu([DashboardItem, .. items, .. links], groups);
    }

    private sealed record SortedGroup(AdminMenuGroup Group, bool Top, int Order, int ModuleOrder);
}
