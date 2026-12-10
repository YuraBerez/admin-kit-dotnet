namespace AdminKit.FeatureFlags;

/// <summary>The settings of the dynamic keys (plan 3.4): the prefix and the quota.</summary>
/// <param name="Prefix">The configuration path of every dynamic key.</param>
/// <param name="MaxKeys">The most keys.</param>
/// <param name="MaxTotalBytes">The most bytes of all values together.</param>
internal sealed record DynamicKeySettings(string Prefix, int MaxKeys, int MaxTotalBytes)
{
    public const int MaxKeysLimit = 1000;

    public const int MinTotalBytes = 64 * 1024;

    public const int MaxTotalBytesLimit = 4 * 1024 * 1024;

    /// <summary>The most segments of the prefix.</summary>
    public const int MaxPrefixSegments = 3;

    /// <summary>The full key of a name: <c>&lt;Prefix&gt;:&lt;name&gt;</c>.</summary>
    public string FullKey(string name) => Prefix + ":" + name;

    /// <summary>True when <paramref name="key"/> is under the prefix.</summary>
    public bool IsUnder(string key) => key is not null && key.StartsWith(Prefix + ":", StringComparison.OrdinalIgnoreCase);

    /// <summary>The name of a full key: the part after the prefix.</summary>
    public string NameOf(string fullKey) => IsUnder(fullKey) ? fullKey[(Prefix.Length + 1)..] : fullKey;

    /// <summary>The problems of the settings and the declarations, for the start check.</summary>
    public IEnumerable<string> Problems(IEnumerable<FlagDeclaration> declarations)
    {
        if (!FlagKeys.IsValidKey(Prefix) || Prefix.Split(':').Length > MaxPrefixSegments)
        {
            yield return $"AllowDynamicKeys: the prefix \"{Prefix}\" is not valid. Use 1 to {MaxPrefixSegments} segments of letters, digits and _ (each starts with a letter), joined by ':'.";
            yield break;
        }

        if (FlagKeys.SecretWord(Prefix) is { } word)
        {
            yield return $"AllowDynamicKeys: the prefix \"{Prefix}\" looks like a secret (\"{word}\").";
        }

        if (MaxKeys is < 1 or > MaxKeysLimit)
        {
            yield return $"AllowDynamicKeys: MaxKeys must be 1 to {MaxKeysLimit}.";
        }

        if (MaxTotalBytes is < MinTotalBytes or > MaxTotalBytesLimit)
        {
            yield return $"AllowDynamicKeys: MaxTotalBytes must be {MinTotalBytes} to {MaxTotalBytesLimit}.";
        }

        foreach (var declaration in declarations)
        {
            if (Related(declaration.Key, Prefix))
            {
                yield return $"AllowDynamicKeys: the prefix \"{Prefix}\" is, or is a parent or a child of, the declared key \"{declaration.Key}\". A dynamic key must never shadow a declared key.";
            }
        }
    }

    /// <summary>True when two keys are the same, or one is a parent of the other (one key cannot be a value and a section).</summary>
    public static bool Related(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || a.StartsWith(b + ":", StringComparison.OrdinalIgnoreCase)
        || b.StartsWith(a + ":", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The rules for the name of a dynamic key (plan 3.4).</summary>
internal static class DynamicKeyNames
{
    public const int MaxLength = 100;

    public const int MaxSegments = 4;

    /// <summary>The problem of a name, as a text for the admin, or null when the name is valid.</summary>
    public static string? Problem(DynamicKeySettings settings, string? name)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrEmpty(name))
        {
            return "Enter a name.";
        }

        if (name.Length > MaxLength)
        {
            return $"The name is longer than {MaxLength} characters.";
        }

        if (!FlagKeys.IsValidKey(name) || name.Split(':').Length > MaxSegments)
        {
            return $"Use 1 to {MaxSegments} parts of letters, digits and _ (each part starts with a letter), joined by ':'.";
        }

        if (FlagKeys.SecretWord(name) is { } word)
        {
            return $"The name looks like a secret (\"{word}\"). Never store a secret as a key.";
        }

        return settings.FullKey(name).Length > FlagKeys.MaxLength ? $"The key is longer than {FlagKeys.MaxLength} characters." : null;
    }
}
