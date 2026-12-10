using System.Text;
using System.Text.RegularExpressions;

namespace AdminKit.FeatureFlags;

/// <summary>The syntax of a flag key and the check for a key name that looks like a secret (plan 3.1, 3.3).</summary>
internal static partial class FlagKeys
{
    /// <summary>The longest key.</summary>
    public const int MaxLength = 200;

    /// <summary>The most segments of a key.</summary>
    public const int MaxSegments = 8;

    // Whole words, or two adjacent words joined. Not substrings: "HotPaths", "Footprint", "Recovery"
    // and "MaxTokens" are valid keys.
    private static readonly HashSet<string> SecretWords = new(StringComparer.Ordinal)
    {
        "password", "passwd", "passphrase", "pwd", "secret", "secrets", "apikey", "privatekey", "accesskey",
        "signingkey", "encryptionkey", "clientsecret", "connectionstring", "connectionstrings", "credential",
        "credentials", "accesstoken", "refreshtoken", "bearertoken", "idtoken", "sastoken",
    };

    /// <summary>True when <paramref name="key"/> is 1 to 8 segments <c>[A-Za-z][A-Za-z0-9_]*</c> joined by <c>:</c>, at most 200 characters.</summary>
    public static bool IsValidKey(string key) =>
        !string.IsNullOrEmpty(key) && key.Length <= MaxLength && KeyPattern().IsMatch(key) && key.Split(':').Length <= MaxSegments;

    /// <summary>The word that makes <paramref name="key"/> look like a secret, or null.</summary>
    public static string? SecretWord(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var segments = key.Split(':');
        if (string.Equals(segments[0], "ConnectionStrings", StringComparison.OrdinalIgnoreCase))
        {
            return "connectionstrings";
        }

        foreach (var segment in segments)
        {
            if (string.Equals(segment, "token", StringComparison.OrdinalIgnoreCase))
            {
                return "token";
            }

            var words = Words(segment);
            for (var i = 0; i < words.Count; i++)
            {
                if (SecretWords.Contains(words[i]))
                {
                    return words[i];
                }

                if (i + 1 < words.Count && SecretWords.Contains(words[i] + words[i + 1]))
                {
                    return words[i] + words[i + 1];
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The lower case words of a segment: a break at <c>_</c> and digits (dropped), before an upper case
    /// letter after a lower case letter, and before the last upper case letter of a run that a lower case
    /// letter follows (<c>APIKey</c> gives <c>api</c>, <c>key</c>).
    /// </summary>
    internal static List<string> Words(string segment)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];
            if (!char.IsLetter(c))
            {
                Flush(words, word);
                continue;
            }

            if (char.IsUpper(c) && word.Length > 0)
            {
                var previous = segment[i - 1];
                var next = i + 1 < segment.Length ? segment[i + 1] : '\0';
                if (char.IsLower(previous) || (char.IsUpper(previous) && char.IsLower(next)))
                {
                    Flush(words, word);
                }
            }

            word.Append(char.ToLowerInvariant(c));
        }

        Flush(words, word);
        return words;
    }

    private static void Flush(List<string> words, StringBuilder word)
    {
        if (word.Length > 0)
        {
            words.Add(word.ToString());
            word.Clear();
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*(:[A-Za-z][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex KeyPattern();
}
