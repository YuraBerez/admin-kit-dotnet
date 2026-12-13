using System.Globalization;
using System.Text;

namespace AdminKit.Components;

/// <summary>Turns a series of values into the points of an SVG polyline.</summary>
internal static class AdminSparkline
{
    /// <summary>
    /// The <c>points</c> attribute of a polyline in a <paramref name="width"/> by <paramref name="height"/> box. The
    /// highest value is at the top, the lowest at the bottom; equal values give a line in the middle.
    /// </summary>
    public static string Points(IReadOnlyList<decimal> values, double width, double height, double padding)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return string.Empty;
        }

        var min = values.Min();
        var max = values.Max();
        var span = (double)(max - min);
        var builder = new StringBuilder();
        for (var i = 0; i < values.Count; i++)
        {
            var x = values.Count == 1 ? width / 2 : i * width / (values.Count - 1);
            var y = span == 0 ? height / 2 : padding + ((double)(max - values[i]) / span * (height - (2 * padding)));
            builder.Append(CultureInfo.InvariantCulture, $"{x:0.##},{y:0.##} ");
        }

        return builder.ToString().TrimEnd();
    }
}
