using System.Globalization;
using Microsoft.Extensions.Localization;

namespace AdminKit.Components;

/// <summary>The change between a value and an earlier value, shared by the stat tile and the rows of the user widgets.</summary>
internal static class AdminStatDelta
{
    /// <summary>(value - previous) / |previous|; null without a value to compare with, or when the earlier value is 0.</summary>
    public static decimal? Compute(decimal? value, decimal? previous) =>
        value is { } v && previous is { } p && p != 0m ? (v - p) / Math.Abs(p) : null;

    public static string Arrow(decimal delta) => delta > 0m ? "▲" : "▼";

    public static string Kind(decimal delta) => delta > 0m ? "up" : delta < 0m ? "down" : "flat";

    public static string Percent(decimal delta) => Math.Abs(delta).ToString("0.#%", CultureInfo.CurrentCulture);

    /// <summary>The text for a screen reader; the arrow and the percent are hidden from it.</summary>
    public static string Text(IStringLocalizer localizer, decimal delta) =>
        delta > 0m ? localizer["StatDeltaUp", Percent(delta)] : delta < 0m ? localizer["StatDeltaDown", Percent(delta)] : localizer["StatDeltaFlat"];
}
