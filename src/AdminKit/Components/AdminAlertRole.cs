namespace AdminKit.Components;

/// <summary>How a screen reader announces an <see cref="AdminAlert"/>.</summary>
public enum AdminAlertRole
{
    /// <summary>A polite message (<c>role="status"</c>). It does not interrupt the user.</summary>
    Status,

    /// <summary>An urgent message (<c>role="alert"</c>). It interrupts the user.</summary>
    Alert,
}
