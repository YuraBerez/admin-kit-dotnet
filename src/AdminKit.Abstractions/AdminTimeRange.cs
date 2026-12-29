namespace AdminKit;

/// <summary>A time range <c>[Since, Before)</c>: the start is included, the end is not.</summary>
/// <param name="Since">The start, included.</param>
/// <param name="Before">The end, not included.</param>
public readonly record struct AdminTimeRange(DateTimeOffset Since, DateTimeOffset Before);
