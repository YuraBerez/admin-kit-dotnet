namespace AdminKit.Components;

/// <summary>A file that <see cref="AdminFileInput"/> did not accept. No stream of it was opened.</summary>
public sealed class AdminFileRejection
{
    internal AdminFileRejection(string name, AdminFileRejectionReason reason)
    {
        Name = name;
        Reason = reason;
    }

    /// <summary>The file name from the browser. It is user input: do not trust it.</summary>
    public string Name { get; }

    /// <summary>The reason.</summary>
    public AdminFileRejectionReason Reason { get; }
}
