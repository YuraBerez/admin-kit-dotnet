using System.Diagnostics.CodeAnalysis;

namespace AdminKit;

/// <summary>
/// The logical path of a file or a folder in a file store, for example <c>images/2026/logo.png</c>.
/// It is always canonical: the same text appears in the admin, in the audit log, in the public
/// URL and in the store. Use <see cref="TryParse"/> for text from outside.
/// </summary>
/// <remarks>
/// Rules: segments are separated by <c>/</c>; no leading or trailing separator; no empty segment; a
/// segment has 1 to 100 characters from <c>a-z 0-9 . _ -</c>, does not start or end with a dot and is
/// not a Windows device name; at most 8 segments and 400 characters. The rules also exclude
/// <c>..</c>, back slashes, <c>%</c>, <c>:</c> and control characters.
/// </remarks>
public readonly struct AdminFilePath : IEquatable<AdminFilePath>
{
    /// <summary>The longest path.</summary>
    public const int MaxLength = 400;

    /// <summary>The most segments in a path.</summary>
    public const int MaxDepth = 8;

    /// <summary>The longest segment.</summary>
    public const int MaxSegmentLength = 100;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.Ordinal)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private readonly string? _value;

    private AdminFilePath(string value) => _value = value;

    /// <summary>The canonical text; empty for <c>default</c>.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>True for <c>default</c>, which is not a valid path.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <summary>The last segment (the name of the file or folder).</summary>
    public string Name
    {
        get
        {
            var value = Value;
            return value[(value.LastIndexOf('/') + 1)..];
        }
    }

    /// <summary>The folder that holds this path, or null for a path at the root.</summary>
    public AdminFilePath? Parent
    {
        get
        {
            var value = Value;
            var slash = value.LastIndexOf('/');
            return slash < 0 ? null : new AdminFilePath(value[..slash]);
        }
    }

    /// <summary>The segments, first to last.</summary>
    public IReadOnlyList<string> Segments => Value.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Checks <paramref name="text"/> and returns the path.</summary>
    /// <param name="text">The text, for example from a query string.</param>
    /// <param name="path">The path when the text is canonical.</param>
    /// <returns>True when <paramref name="text"/> is a canonical path.</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, out AdminFilePath path)
    {
        path = default;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return false;
        }

        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '/')
            {
                continue;
            }

            if (!IsValidSegment(text.AsSpan(start, i - start)) || ++depth > MaxDepth)
            {
                return false;
            }

            start = i + 1;
        }

        path = new AdminFilePath(text);
        return true;
    }

    /// <summary>Like <see cref="TryParse"/>, but throws.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The path.</returns>
    /// <exception cref="ArgumentException"><paramref name="text"/> is not a canonical path.</exception>
    public static AdminFilePath Parse(string? text) =>
        TryParse(text, out var path) ? path : throw new ArgumentException("The value is not a valid file path.", nameof(text));

    /// <summary>Returns true when <paramref name="segment"/> is a valid name for one path segment.</summary>
    /// <param name="segment">The text.</param>
    /// <returns>True when valid.</returns>
    public static bool IsValidSegment(ReadOnlySpan<char> segment)
    {
        if (segment.Length is 0 or > MaxSegmentLength || segment[0] == '.' || segment[^1] == '.')
        {
            return false;
        }

        foreach (var c in segment)
        {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-'))
            {
                return false;
            }
        }

        var dot = segment.IndexOf('.');
        var stem = dot < 0 ? segment : segment[..dot];
        return !DeviceNames.Contains(stem.ToString());
    }

    /// <summary>The path of <paramref name="segment"/> inside this folder (or at the root for <c>default</c>).</summary>
    /// <param name="segment">A valid segment.</param>
    /// <returns>The combined path.</returns>
    /// <exception cref="ArgumentException">The result is not a valid path.</exception>
    public AdminFilePath Combine(string segment) => Parse(IsEmpty ? segment : $"{Value}/{segment}");

    /// <inheritdoc/>
    public bool Equals(AdminFilePath other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is AdminFilePath other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value;

    /// <summary>Compares two paths by their text.</summary>
    public static bool operator ==(AdminFilePath left, AdminFilePath right) => left.Equals(right);

    /// <summary>Compares two paths by their text.</summary>
    public static bool operator !=(AdminFilePath left, AdminFilePath right) => !left.Equals(right);
}
