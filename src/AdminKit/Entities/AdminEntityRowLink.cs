using AdminKit.Authorization;

namespace AdminKit.Entities;

/// <summary>
/// A host link on the rows of an entity (<c>e.AddRowLink</c>): a label, an optional icon and a URL
/// template with the <c>{id}</c> placeholder. The list shows it in the row actions and the detail
/// page shows it in the row bar, for an admin who has the permission.
/// </summary>
internal sealed record AdminEntityRowLink(string Label, string UrlTemplate, string? Icon, string? Permission)
{
    /// <summary>The placeholder of the row ID in the URL template.</summary>
    public const string Placeholder = "{id}";

    /// <summary>
    /// Checks a URL template: a relative URL (no scheme, no host, no backslash, no control
    /// character) that contains <c>{id}</c>. Returns the reason when it is not valid, else null.
    /// </summary>
    public static string? Check(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return "the URL template is empty";
        }

        if (!template.Contains(Placeholder, StringComparison.Ordinal))
        {
            return $"the URL template has no {Placeholder} placeholder";
        }

        if (template.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\'))
        {
            return "the URL template has a space, a control character or a backslash";
        }

        if (template.StartsWith("//", StringComparison.Ordinal))
        {
            return "the URL template starts with '//' (a host); use a relative URL";
        }

        // A scheme is a colon before the first '/', '?' or '#'.
        var end = template.IndexOfAny(['/', '?', '#']);
        var head = end < 0 ? template : template[..end];
        if (head.Contains(':', StringComparison.Ordinal))
        {
            return "the URL template has a scheme; use a relative URL";
        }

        return Uri.TryCreate(template, UriKind.Relative, out _) ? null : "the URL template is not a valid relative URL";
    }

    /// <summary>The URL of a row: the ID is URL-encoded.</summary>
    public string Href(string id) =>
        UrlTemplate.Replace(Placeholder, Uri.EscapeDataString(id), StringComparison.Ordinal);
}

/// <summary>Which row links of an entity an admin may see.</summary>
internal static class AdminEntityRowLinks
{
    /// <summary>The links without a permission and the links whose permission the admin has.</summary>
    public static async Task<List<AdminEntityRowLink>> VisibleAsync(AdminEntity entity, IAdminAuthorization access)
    {
        var visible = new List<AdminEntityRowLink>();
        foreach (var link in entity.RowLinks)
        {
            if (link.Permission is null || await access.HasPermissionAsync(link.Permission))
            {
                visible.Add(link);
            }
        }

        return visible;
    }
}
