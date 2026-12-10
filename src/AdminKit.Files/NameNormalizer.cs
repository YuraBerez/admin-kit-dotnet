using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AdminKit.Files;

/// <summary>A normalized upload name: a stem and a lower-case extension.</summary>
internal readonly record struct NormalizedName(string Stem, string Extension)
{
    /// <summary>The name for attempt <paramref name="attempt"/>: 1 is the plain name, then <c>-2</c> to <c>-20</c>, then a random suffix.</summary>
    public string Candidate(int attempt)
    {
        var suffix = attempt switch
        {
            <= 1 => string.Empty,
            <= NameNormalizer.MaxNumberedAttempt => "-" + attempt.ToString(CultureInfo.InvariantCulture),
            _ => "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3)),
        };
        var stem = Stem.Length + suffix.Length > NameNormalizer.MaxStemLength ? Stem[..(NameNormalizer.MaxStemLength - suffix.Length)].TrimEnd('-') : Stem;
        return $"{stem}{suffix}.{Extension}";
    }
}

/// <summary>Turns a name from the browser into a safe path segment (plan, 4.2).</summary>
internal static class NameNormalizer
{
    public const int MaxStemLength = 80;
    public const int MaxNumberedAttempt = 20;
    private const int MaxExtensionLength = 10;
    private const string Fallback = "file";
    private const string FolderFallback = "folder";

    private static readonly HashSet<string> DeviceNames = new(StringComparer.Ordinal)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    /// <summary>Normalizes a file name. Returns null when it has no usable extension.</summary>
    public static NormalizedName? NormalizeFile(string? browserName)
    {
        var name = LastSegment(browserName);
        var dot = name.LastIndexOf('.');
        if (dot < 0 || dot == name.Length - 1)
        {
            return null;
        }

        var extension = Fold(name[(dot + 1)..]);
        if (extension.Length is 0 or > MaxExtensionLength || !extension.All(char.IsAsciiLetterOrDigit))
        {
            return null;
        }

        return new NormalizedName(Stem(name[..dot], Fallback), extension);
    }

    /// <summary>Normalizes a folder name. Never returns an invalid segment.</summary>
    public static string NormalizeFolder(string? browserName) => Stem(LastSegment(browserName), FolderFallback);

    private static string LastSegment(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        var cut = name.AsSpan().LastIndexOfAny('/', '\\');
        return (cut >= 0 ? name[(cut + 1)..] : name).Trim();
    }

    private static string Stem(string raw, string fallback)
    {
        var folded = Fold(raw);
        var builder = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var stem = builder.ToString().Trim('-');
        if (stem.Length > MaxStemLength)
        {
            stem = stem[..MaxStemLength].TrimEnd('-');
        }

        if (stem.Length == 0)
        {
            stem = fallback;
        }

        return DeviceNames.Contains(stem) ? stem + "-file" : stem;
    }

    // Letters without marks, lower case, ASCII where a Latin letter folds to ASCII.
    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
