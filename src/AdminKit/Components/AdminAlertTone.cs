namespace AdminKit.Components;

/// <summary>The tone of an <see cref="AdminAlert"/>.</summary>
public enum AdminAlertTone
{
    /// <summary>A neutral note.</summary>
    Info,

    /// <summary>An action worked.</summary>
    Success,

    /// <summary>Something needs attention.</summary>
    Warning,

    /// <summary>An action failed.</summary>
    Error,
}
