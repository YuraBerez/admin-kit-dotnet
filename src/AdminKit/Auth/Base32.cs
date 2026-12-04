namespace AdminKit.Auth;

/// <summary>RFC 4648 Base32 (alphabet <c>A-Z2-7</c>), without padding on encode.</summary>
internal static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static bool IsDigit(char c) => c is >= 'A' and <= 'Z' or >= '2' and <= '7';

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var chars = new char[(data.Length * 8 + 4) / 5];
        var index = 0;
        var buffer = 0;
        var bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                chars[index++] = Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            chars[index++] = Alphabet[(buffer << (5 - bits)) & 31];
        }

        return new string(chars, 0, index);
    }

    /// <summary>Decodes upper or lower case text; <c>=</c> padding at the end is allowed.</summary>
    /// <exception cref="FormatException">A character is not Base32.</exception>
    public static byte[] Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.AsSpan().TrimEnd('=');
        var bytes = new byte[trimmed.Length * 5 / 8];
        var index = 0;
        var buffer = 0;
        var bits = 0;
        foreach (var c in trimmed)
        {
            var upper = char.ToUpperInvariant(c);
            if (!IsDigit(upper))
            {
                throw new FormatException("The text is not Base32.");
            }

            buffer = (buffer << 5) | Alphabet.IndexOf(upper, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes[index++] = (byte)(buffer >> (bits - 8));
                bits -= 8;
            }
        }

        return bytes;
    }
}
