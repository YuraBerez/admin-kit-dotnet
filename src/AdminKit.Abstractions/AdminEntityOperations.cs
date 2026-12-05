namespace AdminKit;

/// <summary>
/// The operations that the admin offers on a registered host entity. Each enabled operation has its
/// own permission <c>entities.&lt;key&gt;.&lt;operation&gt;</c>.
/// </summary>
[Flags]
public enum AdminEntityOperations
{
    /// <summary>Nothing. Not a valid value for an entity: the start stops.</summary>
    None = 0,

    /// <summary>The list and the detail page (<c>entities.&lt;key&gt;.read</c>). Every other operation also needs it.</summary>
    Read = 1,

    /// <summary>Add a row (<c>entities.&lt;key&gt;.create</c>).</summary>
    Create = 2,

    /// <summary>Change a row (<c>entities.&lt;key&gt;.update</c>).</summary>
    Update = 4,

    /// <summary>Delete a row (<c>entities.&lt;key&gt;.delete</c>).</summary>
    Delete = 8,

    /// <summary>Download the filtered list as CSV (<c>entities.&lt;key&gt;.export</c>, sensitive by default).</summary>
    Export = 16,
}
