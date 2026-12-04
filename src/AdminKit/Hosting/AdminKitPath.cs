namespace AdminKit.Hosting;

/// <summary>The prefix that <c>MapAdminKit</c> mapped. One per host.</summary>
internal sealed class AdminKitPath
{
    private static readonly char[] ForbiddenCharacters = ['{', '}', '*', '?', '#'];

    private readonly Lock _lock = new();

    /// <summary>The prefix, for example <c>/admin</c>; null before <c>MapAdminKit</c>.</summary>
    public string? Prefix { get; private set; }

    public bool IsMapped => Prefix is not null;

    public void SetMapped(string prefix)
    {
        lock (_lock)
        {
            if (Prefix is not null)
            {
                throw new InvalidOperationException(
                    $"app.MapAdminKit(...) was called more than once (first with '{Prefix}'). Call it once.");
            }

            Prefix = prefix;
        }
    }

    /// <summary>Returns the reason why <paramref name="prefix"/> is not valid, or null.</summary>
    public static string? Validate(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length < 2 || prefix[0] != '/')
        {
            return $"The AdminKit prefix '{prefix}' must start with '/' and must not be '/', for example \"/admin\".";
        }

        if (prefix[^1] == '/')
        {
            return $"The AdminKit prefix '{prefix}' must not end with '/'.";
        }

        if (prefix.Contains("//", StringComparison.Ordinal))
        {
            return $"The AdminKit prefix '{prefix}' must not contain an empty segment.";
        }

        if (prefix.IndexOfAny(ForbiddenCharacters) >= 0 || prefix.Any(char.IsWhiteSpace))
        {
            return $"The AdminKit prefix '{prefix}' must not contain white space or the characters {{ }} * ? #.";
        }

        return null;
    }
}
