using System.Buffers.Text;
using System.Globalization;
using System.Text;
using AdminKit.Audit;
using AdminKit.Mcp.Pipeline;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The cursor of <c>search_audit</c> (ADR-0024, amendment "audit tools"): <c>a1.</c> and the base64url (no padding)
/// of the ASCII text <c>&lt;fromTicks&gt;_&lt;ticks&gt;_&lt;id&gt;</c>. <c>ticks</c> and <c>id</c> are the position of the
/// reader cursor; <c>fromTicks</c> is the effective <c>from</c> of the first page, so one paging run has one window.
/// The cursor is not signed. Every failure of <see cref="Decode"/> is <c>invalid_argument</c> with the fixed text; no
/// part of the input is ever echoed.
/// </summary>
internal static class McpAuditCursor
{
    /// <summary>The version prefix.</summary>
    public const string Prefix = "a1.";

    /// <summary>The longest accepted cursor. The longest valid one has about 83 characters.</summary>
    public const int MaxLength = 96;

    /// <summary>The text of a cursor for the window start <paramref name="from"/> and the reader position <paramref name="position"/>.</summary>
    public static string Encode(DateTimeOffset from, AdminAuditCursor position)
    {
        ArgumentNullException.ThrowIfNull(position);
        return Prefix + Base64Url.EncodeToString(Encoding.ASCII.GetBytes(Text(from.UtcTicks, position.OccurredAt.UtcTicks, position.Id)));
    }

    /// <summary>The window start and the position of a cursor text.</summary>
    /// <exception cref="AdminMcpRefusal"><c>invalid_argument</c>: the text is not a canonical cursor of this tool.</exception>
    public static (DateTimeOffset From, AdminAuditCursor Position) Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (TryDecode(text) is not { } decoded)
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.InvalidArgument);
        }

        return decoded;
    }

    private static (DateTimeOffset, AdminAuditCursor)? TryDecode(string text)
    {
        if (text.Length is 0 or > MaxLength || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(text.AsSpan(Prefix.Length));
        }
        catch (FormatException)
        {
            return null;
        }

        if (bytes.Any(b => b > 0x7F))
        {
            return null;
        }

        var parts = Encoding.ASCII.GetString(bytes).Split('_');
        if (parts.Length != 3
            || !TryTicks(parts[0], out var fromTicks)
            || !TryTicks(parts[1], out var ticks)
            || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || id < 1
            || AdminAuditCursor.Parse(parts[1] + "_" + parts[2]) is not { } position)
        {
            return null;
        }

        // Canonical form: no leading zeros, no other number form, the exact base64url text.
        return string.Equals(Encode(new DateTimeOffset(fromTicks, TimeSpan.Zero), position), text, StringComparison.Ordinal)
            ? (new DateTimeOffset(fromTicks, TimeSpan.Zero), position)
            : null;
    }

    private static bool TryTicks(string part, out long ticks)
    {
        ticks = 0;
        return part.Length > 0
            && part.All(char.IsAsciiDigit)
            && long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
            && ticks >= 1 && ticks <= DateTimeOffset.MaxValue.UtcTicks;
    }

    private static string Text(long fromTicks, long ticks, long id) =>
        string.Create(CultureInfo.InvariantCulture, $"{fromTicks}_{ticks}_{id}");
}

/// <summary>
/// The time window of <c>search_audit</c>: 7 days when no end is given, at most 31 days (ADR-0024, amendment "audit tools").
/// </summary>
internal static class McpAuditWindow
{
    /// <summary>The window when the agent gives no <c>from</c>.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromDays(7);

    /// <summary>The longest window, and the oldest <c>from</c> when <c>to</c> is open.</summary>
    public static readonly TimeSpan Max = TimeSpan.FromDays(31);

    /// <summary>The effective <c>from</c> and the <c>to</c> (null: open), by the matrix of the tool description.</summary>
    /// <exception cref="AdminMcpRefusal"><c>invalid_argument</c>: <c>to</c> is not after <c>from</c>, or the window is too long.</exception>
    public static (DateTimeOffset From, DateTimeOffset? To) Resolve(DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset now)
    {
        if (from is null)
        {
            if (to is null)
            {
                return (now - Default, null);
            }

            return to.Value.UtcTicks - Default.Ticks < 1
                ? throw new AdminMcpRefusal(AdminMcpErrorCodes.InvalidArgument)
                : (new DateTimeOffset(to.Value.UtcTicks - Default.Ticks, TimeSpan.Zero), to.Value.ToUniversalTime());
        }

        var start = from.Value.ToUniversalTime();
        if (to is null)
        {
            return now.UtcTicks - start.UtcTicks > Max.Ticks ? throw new AdminMcpRefusal(AdminMcpErrorCodes.InvalidArgument) : (start, null);
        }

        var end = to.Value.ToUniversalTime();
        return end <= start || end.UtcTicks - start.UtcTicks > Max.Ticks
            ? throw new AdminMcpRefusal(AdminMcpErrorCodes.InvalidArgument)
            : (start, end);
    }
}
