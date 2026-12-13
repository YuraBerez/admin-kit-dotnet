namespace AdminKit.Components;

/// <summary>The look of an <see cref="AdminButton"/>.</summary>
public enum AdminButtonKind
{
    /// <summary>The main action of a view: filled in the brand colour. Use one for each view.</summary>
    Primary,

    /// <summary>Any other action: outlined with a neutral border.</summary>
    Secondary,

    /// <summary>A destructive action: filled in the error colour. Use it in a confirm dialog and for a delete row action.</summary>
    Danger,

    /// <summary>A low-risk action such as cancel or a link: text only.</summary>
    Quiet,
}
