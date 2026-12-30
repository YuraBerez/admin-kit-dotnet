using System.Buffers.Binary;
using System.Buffers.Text;

namespace AdminKit.Mcp.Tools;

/// <summary>
/// The version text of a row (ADR-0024, D7): <c>v1.</c> and the base64url (no padding) of one part for each
/// concurrency token value in model order. A part is a type tag and its bytes: <c>uint</c> (4), <c>int</c> (4),
/// <c>long</c> (8), <c>Guid</c> (16), <c>DateTime</c> (UTC ticks, 8), <c>DateTimeOffset</c> (UTC ticks, 8),
/// <c>byte[]</c> (a 4-byte length, then the bytes), or the tag of null. The tag comes from the runtime type of
/// the value, so no EF model read is needed.
/// </summary>
internal static class McpVersion
{
    public const string Prefix = "v1.";

    /// <summary>The longest version text that the decoder reads.</summary>
    public const int MaxLength = 4096;

    private const byte Null = 0;
    private const byte UInt = 1;
    private const byte Int = 2;
    private const byte Long = 3;
    private const byte Id = 4;
    private const byte Time = 5;
    private const byte Offset = 6;
    private const byte Bytes = 7;

    /// <summary>The text of the values, or null without a version or with a value of another type.</summary>
    public static string? Encode(IReadOnlyList<object?>? values)
    {
        if (values is null || values.Count == 0)
        {
            return null;
        }

        var buffer = new List<byte>();
        foreach (var value in values)
        {
            switch (value)
            {
                case null:
                    buffer.Add(Null);
                    break;
                case uint u:
                    Add(buffer, UInt, 4, s => BinaryPrimitives.WriteUInt32LittleEndian(s, u));
                    break;
                case int i:
                    Add(buffer, Int, 4, s => BinaryPrimitives.WriteInt32LittleEndian(s, i));
                    break;
                case long l:
                    Add(buffer, Long, 8, s => BinaryPrimitives.WriteInt64LittleEndian(s, l));
                    break;
                case Guid g:
                    buffer.Add(Id);
                    buffer.AddRange(g.ToByteArray());
                    break;
                case DateTime t:
                    var utc = t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t;
                    Add(buffer, Time, 8, s => BinaryPrimitives.WriteInt64LittleEndian(s, utc.Ticks));
                    break;
                case DateTimeOffset o:
                    Add(buffer, Offset, 8, s => BinaryPrimitives.WriteInt64LittleEndian(s, o.UtcTicks));
                    break;
                case byte[] b:
                    Add(buffer, Bytes, 4, s => BinaryPrimitives.WriteInt32LittleEndian(s, b.Length));
                    buffer.AddRange(b);
                    break;
                default:
                    return null;
            }
        }

        return Prefix + Base64Url.EncodeToString([.. buffer]);
    }

    /// <summary>The values of a version text with exactly <paramref name="parts"/> parts, or false (a wrong prefix, bad base64url, a wrong tag, a wrong part count).</summary>
    public static bool TryDecode(string? text, int parts, out IReadOnlyList<object?> values)
    {
        values = [];
        if (text is null || text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.Ordinal) || text.Length == Prefix.Length)
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(text.AsSpan(Prefix.Length));
        }
        catch (FormatException)
        {
            return false;
        }

        var result = new List<object?>();
        var span = bytes.AsSpan();
        while (span.Length > 0)
        {
            var tag = span[0];
            span = span[1..];
            object? value;
            switch (tag)
            {
                case Null:
                    value = null;
                    break;
                case UInt when span.Length >= 4:
                    value = BinaryPrimitives.ReadUInt32LittleEndian(span);
                    span = span[4..];
                    break;
                case Int when span.Length >= 4:
                    value = BinaryPrimitives.ReadInt32LittleEndian(span);
                    span = span[4..];
                    break;
                case Long when span.Length >= 8:
                    value = BinaryPrimitives.ReadInt64LittleEndian(span);
                    span = span[8..];
                    break;
                case Id when span.Length >= 16:
                    value = new Guid(span[..16]);
                    span = span[16..];
                    break;
                case Time or Offset when span.Length >= 8:
                    var ticks = BinaryPrimitives.ReadInt64LittleEndian(span);
                    if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                    {
                        return false;
                    }

                    // Each branch boxes on its own: a conditional of the two types would convert a DateTime to a DateTimeOffset.
                    if (tag == Time)
                    {
                        value = new DateTime(ticks, DateTimeKind.Utc);
                    }
                    else
                    {
                        value = new DateTimeOffset(ticks, TimeSpan.Zero);
                    }

                    span = span[8..];
                    break;
                case Bytes when span.Length >= 4:
                    var length = BinaryPrimitives.ReadInt32LittleEndian(span);
                    span = span[4..];
                    if (length < 0 || length > span.Length)
                    {
                        return false;
                    }

                    value = span[..length].ToArray();
                    span = span[length..];
                    break;
                default:
                    return false;
            }

            result.Add(value);
        }

        if (result.Count != parts)
        {
            return false;
        }

        values = result;
        return true;
    }

    private static void Add(List<byte> buffer, byte tag, int size, SpanAction write)
    {
        buffer.Add(tag);
        Span<byte> part = stackalloc byte[8];
        write(part[..size]);
        buffer.AddRange(part[..size].ToArray());
    }

    private delegate void SpanAction(Span<byte> span);
}
