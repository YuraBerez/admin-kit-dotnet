namespace AdminKit.Components;

/// <summary>The tone of an <see cref="AdminStatusChip"/>. The chip always shows an icon and a text, never colour only.</summary>
public enum AdminStatusTone
{
    /// <summary>No colour: the state is neither good nor bad.</summary>
    Neutral,

    /// <summary>The state is good, for example active or paid.</summary>
    Success,

    /// <summary>The state needs attention, for example locked or expiring.</summary>
    Warning,

    /// <summary>The state is bad, for example failed or blocked.</summary>
    Error,
}
