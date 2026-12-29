namespace AdminKit.Components;

/// <summary>One choice of an <see cref="AdminSelect{T}"/>.</summary>
/// <typeparam name="T">The type of the value.</typeparam>
/// <param name="Value">The value that the choice sets.</param>
/// <param name="Text">The text that the user sees. Use a translated text.</param>
public sealed record AdminSelectOption<T>(T Value, string Text);
