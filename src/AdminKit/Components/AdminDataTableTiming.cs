namespace AdminKit.Components;

/// <summary>
/// Optional timing of the data table. Not registered in a host: the table then waits 300 ms after the last key
/// of the search box, on the real clock (a host clock that a test fixes must not stop a UI debounce). A test
/// registers it with a short delay.
/// </summary>
internal sealed class AdminDataTableTiming
{
    public TimeSpan SearchDelay { get; init; } = AdminDataTable<object>.DefaultSearchDelay;
}
