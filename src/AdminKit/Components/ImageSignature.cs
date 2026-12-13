namespace AdminKit.Components;

/// <summary>Finds a PNG, JPEG or WebP image from its first bytes.</summary>
internal static class ImageSignature
{
    public static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if (StartsWith(bytes, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        {
            return "image/png";
        }

        if (StartsWith(bytes, 0xFF, 0xD8, 0xFF))
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 12 && StartsWith(bytes, (byte)'R', (byte)'I', (byte)'F', (byte)'F') && StartsWith(bytes[8..], (byte)'W', (byte)'E', (byte)'B', (byte)'P'))
        {
            return "image/webp";
        }

        return null;
    }

    private static bool StartsWith(ReadOnlySpan<byte> bytes, params byte[] prefix) => bytes.StartsWith(prefix);
}
