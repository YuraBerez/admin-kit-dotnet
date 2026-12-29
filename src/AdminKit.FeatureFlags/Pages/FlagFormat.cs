using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace AdminKit.FeatureFlags.Pages;

/// <summary>What the dynamic section of the page shows and does: the list, the filter and the actions of the page.</summary>
internal sealed record FlagDynamicContext(
    FlagDynamicList List,
    bool CanManage,
    bool Writable,
    string? Filter,
    EventCallback New,
    EventCallback<FlagDynamicRow> Edit,
    EventCallback<FlagDynamicRow> Schema,
    EventCallback<FlagDynamicRow> Delete,
    int Version);

/// <summary>The text forms of values, times and sizes on the page.</summary>
internal static class FlagFormat
{
    /// <summary>The longest value that a list row shows; the panel shows the whole value.</summary>
    public const int ListLength = 200;

    public static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>The size in KB or MB with the invariant format, for the quota line.</summary>
    public static string Size(long bytes) =>
        bytes >= 1024 * 1024
            ? (bytes / (1024d * 1024d)).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
            : Math.Ceiling(bytes / 1024d).ToString("0", CultureInfo.InvariantCulture) + " KB";

    /// <summary>A value for a list row: On or Off for a bool, the text cut after <see cref="ListLength"/> characters for the others.</summary>
    public static string Short(string? value, string valueType, string on, string off, string empty)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (valueType == "bool" && bool.TryParse(value, out var isOn))
        {
            return isOn ? on : off;
        }

        if (value.Length == 0)
        {
            return empty;
        }

        return value.Length > ListLength ? value[..ListLength] + "..." : value;
    }
}
