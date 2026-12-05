namespace AdminKit;

/// <summary>An allowed value of a <see cref="AdminUserFieldKind.Choice"/> field.</summary>
/// <param name="Value">The value that the store gets and returns.</param>
/// <param name="Label">A strings key or the text of the label.</param>
public sealed record AdminUserChoice(string Value, string Label);
