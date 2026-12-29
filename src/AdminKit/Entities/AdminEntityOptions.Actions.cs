using AdminKit.Entities;

namespace AdminKit;

/// <summary>The actions and the CSV export of an entity registration.</summary>
public sealed partial class AdminEntityOptions<TEntity>
{
    /// <summary>The most rows of one CSV export: 1 to 1,000,000. The default is 100,000. A larger result ends the file at the limit.</summary>
    public int ExportMaxRows { get; set; } = 100_000;

    /// <summary>The time limit of one CSV export: 1 second to 1 hour. The default is 5 minutes.</summary>
    public TimeSpan ExportTimeout { get; set; } = TimeSpan.FromMinutes(5);

    internal List<AdminActionDefinition<AdminEntityRef>> Actions { get; } = [];

    /// <summary>
    /// Adds an action on the rows of the entity: a button on each row and on the detail page
    /// (<see cref="AdminActionScope.Row"/>), on the selection of the list
    /// (<see cref="AdminActionScope.Bulk"/>), or both. The ID is
    /// <c>entities.&lt;key&gt;.&lt;verb&gt;</c>. The permission is a registered permission, for example
    /// <c>entities.&lt;key&gt;.update</c>; the runner also checks <c>entities.&lt;key&gt;.read</c>.
    /// <see cref="AdminActionDefinition{TTarget}.EntityKey"/> can stay null (it is this entity).
    /// For each target the runner first finds the row through the host query filters, the base
    /// scope and the soft-delete filter; a row that it does not find is failed (<c>not_found</c>)
    /// and the action is not called. The start checks the definition.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <returns>These options.</returns>
    public AdminEntityOptions<TEntity> AddAction(AdminActionDefinition<AdminEntityRef> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Actions.Add(action);
        return this;
    }

    internal List<AdminEntityRowLink> RowLinks { get; } = [];

    /// <summary>
    /// Adds a link on the rows of the entity: it shows in the row actions of the list and in the row
    /// bar of the detail page, as a link button. Use it to open a page of your own for the row, for
    /// example <c>/admin/places/media?id={id}</c>. It is not an action: nothing runs, nothing is
    /// audited, and the target page must check its own permission.
    /// </summary>
    /// <param name="label">A key of the AdminKit strings or the text of the link.</param>
    /// <param name="urlTemplate">A relative URL with the <c>{id}</c> placeholder. The row ID is URL-encoded when it replaces the placeholder. A scheme, a host (<c>//host</c>) and a backslash are not allowed.</param>
    /// <param name="icon">An optional Material icon (the SVG path string of an icon) before the label.</param>
    /// <param name="permission">A registered permission that the admin needs to see the link, or null for the read permission of the entity only.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException">The label is empty or the template is not a relative URL with <c>{id}</c>.</exception>
    public AdminEntityOptions<TEntity> AddRowLink(string label, string urlTemplate, string? icon = null, string? permission = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (AdminEntityRowLink.Check(urlTemplate) is { } reason)
        {
            throw new ArgumentException($"The row link '{label}': {reason}.", nameof(urlTemplate));
        }

        RowLinks.Add(new AdminEntityRowLink(label, urlTemplate, icon, string.IsNullOrWhiteSpace(permission) ? null : permission));
        return this;
    }
}
