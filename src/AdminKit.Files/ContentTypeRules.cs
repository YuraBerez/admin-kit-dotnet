using System.Text;
using System.Text.Unicode;

namespace AdminKit.Files;

/// <summary>One supported file type: its extensions, the type that the store keeps, and the byte check.</summary>
internal sealed record FileTypeRule(string MediaType, string StoredContentType, string[] Extensions, bool Attachment, Func<ReadOnlySpan<byte>, bool, bool> Matches)
{
    public bool IsImage => MediaType.StartsWith("image/", StringComparison.Ordinal);
}

/// <summary>
/// The table of supported file types (plan, 4.4) and the deny list (4.3). The extension and the first
/// bytes must both match a rule. The browser content type is never used.
/// </summary>
internal static class ContentTypeRules
{
    /// <summary>The number of leading bytes that the checks read.</summary>
    public const int HeadSize = 8192;

    /// <summary>The media types that are never allowed, also when a host lists them.</summary>
    public static readonly IReadOnlySet<string> DeniedMediaTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "text/html", "application/xhtml+xml", "image/svg+xml", "text/xml", "application/xml", "text/javascript",
        "application/javascript", "application/wasm", "application/x-sh", "application/x-msdownload",
        "application/java-archive", "text/css", "application/x-httpd-php",
    };

    /// <summary>The extensions that are never allowed.</summary>
    public static readonly IReadOnlySet<string> DeniedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "html", "htm", "xhtml", "shtml", "svg", "svgz", "xml", "xsl", "js", "mjs", "css", "wasm", "php", "phtml",
        "asp", "aspx", "jsp", "sh", "bat", "cmd", "ps1", "exe", "dll", "msi", "jar", "hta", "swf",
    };

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static readonly IReadOnlyList<FileTypeRule> All =
    [
        new("image/png", "image/png", ["png"], false, (h, _) => h.StartsWith(PngSignature)),
        new("image/jpeg", "image/jpeg", ["jpg", "jpeg"], false, (h, _) => h.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })),
        new("image/gif", "image/gif", ["gif"], false, (h, _) => h.StartsWith("GIF87a"u8) || h.StartsWith("GIF89a"u8)),
        new("image/webp", "image/webp", ["webp"], false, (h, _) => h.Length >= 12 && h[..4].SequenceEqual("RIFF"u8) && h.Slice(8, 4).SequenceEqual("WEBP"u8)),
        new("image/avif", "image/avif", ["avif"], false, (h, _) => h.Length >= 12 && h.Slice(4, 4).SequenceEqual("ftyp"u8) && (h.Slice(8, 4).SequenceEqual("avif"u8) || h.Slice(8, 4).SequenceEqual("avis"u8))),
        new("application/pdf", "application/pdf", ["pdf"], false, (h, _) => h[..Math.Min(h.Length, 1024)].IndexOf("%PDF-"u8) >= 0),
        new("video/mp4", "video/mp4", ["mp4"], false, (h, _) => h.Length >= 12 && h.Slice(4, 4).SequenceEqual("ftyp"u8)),
        new("video/webm", "video/webm", ["webm"], false, (h, _) => h.StartsWith(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 })),
        new("audio/mpeg", "audio/mpeg", ["mp3"], false, (h, _) => h.StartsWith("ID3"u8) || (h.Length >= 2 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0)),
        new("text/plain", "text/plain; charset=utf-8", ["txt"], true, (h, truncated) => IsText(h, truncated)),
        new("text/csv", "text/csv; charset=utf-8", ["csv"], true, (h, truncated) => IsText(h, truncated)),
        new("application/json", "application/json", ["json"], true, (h, truncated) => IsText(h, truncated) && FirstNonBlankIsJsonStart(h)),
        new("application/zip", "application/zip", ["zip"], true, (h, _) => h.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 })),
    ];

    /// <summary>The media types that are on by default: every row except zip.</summary>
    public static IReadOnlyList<string> DefaultMediaTypes { get; } = [.. All.Where(r => r.MediaType != "application/zip").Select(r => r.MediaType)];

    public static FileTypeRule? ForExtension(string extension) =>
        All.FirstOrDefault(r => r.Extensions.Contains(extension, StringComparer.Ordinal));

    public static FileTypeRule? ForMediaType(string mediaType) =>
        All.FirstOrDefault(r => string.Equals(r.MediaType, mediaType, StringComparison.OrdinalIgnoreCase));

    private static bool IsText(ReadOnlySpan<byte> head, bool truncated)
    {
        if (head.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        // A cut in the middle of a multi-byte character is not an error.
        var length = head.Length;
        if (truncated)
        {
            var back = 0;
            while (back < 3 && back < length && (head[length - 1 - back] & 0xC0) == 0x80)
            {
                back++;
            }

            if (back < length && back < 3 && head[length - 1 - back] >= 0xC0)
            {
                length -= back + 1;
            }
        }

        return Utf8.IsValid(head[..length]);
    }

    private static bool FirstNonBlankIsJsonStart(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(Encoding.UTF8.Preamble))
        {
            head = head[Encoding.UTF8.Preamble.Length..];
        }

        foreach (var b in head)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                continue;
            }

            return b is (byte)'{' or (byte)'[';
        }

        return false;
    }
}
