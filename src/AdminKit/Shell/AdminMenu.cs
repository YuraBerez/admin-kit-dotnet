using MudBlazor;

namespace AdminKit.Shell;

/// <summary>A menu entry. <paramref name="Title"/> and <paramref name="Group"/> are keys of the shell strings; a text that is not a key shows as it is.</summary>
/// <param name="Title">The resource key of the text.</param>
/// <param name="Href">The link, relative to the admin prefix (<c>""</c> is the prefix root).</param>
/// <param name="Icon">The icon (SVG path data).</param>
/// <param name="Page">The page of the link; the menu shows the entry only when the admin may open it.</param>
/// <param name="Group">The resource key of the group; <see langword="null"/> for the top level.</param>
/// <param name="Order">The position in its group and of its group.</param>
internal sealed record AdminMenuItem(string Title, string Href, string Icon, Type Page, string? Group = null, int Order = 0);

/// <summary>A group of menu entries; <see cref="Title"/> is <see langword="null"/> for the top level.</summary>
internal sealed record AdminMenuGroup(string? Title, IReadOnlyList<AdminMenuItem> Items);

/// <summary>
/// The internal menu registry. Top-level entries come first, then the groups by their lowest order
/// and title. Modules (#7) add entries. <see cref="AdminNavMenu"/> hides an entry whose page the
/// admin may not open.
/// </summary>
internal sealed class AdminMenu
{
    public AdminMenu(IEnumerable<AdminMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Groups = items
            .GroupBy(i => i.Group, StringComparer.Ordinal)
            .OrderBy(g => g.Key is not null)
            .ThenBy(g => g.Min(i => i.Order))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AdminMenuGroup(g.Key, [.. g.OrderBy(i => i.Order).ThenBy(i => i.Title, StringComparer.Ordinal)]))
            .ToList();
    }

    public IReadOnlyList<AdminMenuGroup> Groups { get; }

    /// <summary>The built-in entries: the dashboard at the prefix root and the roles in group "Administration".</summary>
    public static AdminMenu CreateDefault() => new(
    [
        new AdminMenuItem("Dashboard", string.Empty, Icons.Material.Outlined.Dashboard, typeof(Dashboard)),
        new AdminMenuItem("RolesTitle", "roles", Icons.Material.Outlined.AdminPanelSettings, typeof(RoleList), "MenuAdministration", 100),
    ]);
}
