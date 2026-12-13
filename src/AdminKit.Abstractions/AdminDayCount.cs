namespace AdminKit;

/// <summary>A count for one calendar day of a time zone.</summary>
/// <param name="Day">The day in the time zone of the query.</param>
/// <param name="Count">The count; 0 when nothing happened that day.</param>
public readonly record struct AdminDayCount(DateOnly Day, long Count);
