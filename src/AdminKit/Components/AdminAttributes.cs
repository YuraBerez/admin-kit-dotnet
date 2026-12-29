namespace AdminKit.Components;

/// <summary>Filters the extra attributes of a kit component, so a page cannot change the look or the behavior.</summary>
internal static class AdminAttributes
{
    /// <summary>Keeps only the <c>aria-*</c> and <c>data-*</c> keys, and <c>autocomplete</c> (a hint for the browser; it cannot change the look).</summary>
    internal static IReadOnlyDictionary<string, object>? Safe(IReadOnlyDictionary<string, object>? attributes) => attributes?
        .Where(a => a.Key.Equals("autocomplete", StringComparison.OrdinalIgnoreCase) || a.Key.StartsWith("aria-", StringComparison.OrdinalIgnoreCase) || a.Key.StartsWith("data-", StringComparison.OrdinalIgnoreCase))
        .ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);
}
