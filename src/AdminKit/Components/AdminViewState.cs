namespace AdminKit.Components;

/// <summary>The state that an <see cref="AdminStateView"/> shows.</summary>
public enum AdminViewState
{
    /// <summary>The data is ready: the child content shows.</summary>
    Ready,

    /// <summary>The data loads: a progress bar shows.</summary>
    Loading,

    /// <summary>There is no data: an empty box with an optional next step shows.</summary>
    Empty,

    /// <summary>The load failed: an error with a reference and an optional retry shows.</summary>
    Error,
}
