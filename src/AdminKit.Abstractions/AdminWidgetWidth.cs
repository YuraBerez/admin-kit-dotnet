namespace AdminKit;

/// <summary>How many columns of the 3-column dashboard grid a widget takes. A narrow screen shows one column.</summary>
public enum AdminWidgetWidth
{
    /// <summary>One column.</summary>
    Third = 1,

    /// <summary>Two columns of three, half the width. The default.</summary>
    Half = 2,

    /// <summary>The full width.</summary>
    Full = 3,
}
