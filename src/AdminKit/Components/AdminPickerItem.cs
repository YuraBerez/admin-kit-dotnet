namespace AdminKit.Components;

/// <summary>One choice of an <see cref="AdminEntityPicker"/>.</summary>
public sealed class AdminPickerItem
{
    /// <summary>Creates a choice.</summary>
    /// <param name="id">The key of the row as invariant text.</param>
    /// <param name="text">The text that the admin sees.</param>
    /// <param name="description">A second line, or null.</param>
    public AdminPickerItem(string id, string text, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(text);
        Id = id;
        Text = text;
        Description = description;
    }

    /// <summary>The key of the row as invariant text. It becomes the value of the picker.</summary>
    public string Id { get; }

    /// <summary>The text that the admin sees.</summary>
    public string Text { get; }

    /// <summary>A second line under the text, or null.</summary>
    public string? Description { get; }
}
