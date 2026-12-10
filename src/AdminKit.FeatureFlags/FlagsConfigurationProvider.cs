using Microsoft.Extensions.Configuration;

namespace AdminKit.FeatureFlags;

/// <summary>
/// The overrides in the configuration (plan 4.2). <see cref="Load"/> does nothing: the poller sets the
/// data. It holds declared keys only, so a row in the table cannot set any other key.
/// </summary>
internal sealed class FlagsConfigurationProvider : ConfigurationProvider
{
    private readonly Lock _gate = new();

    public override void Load()
    {
    }

    /// <summary>Replaces the data and raises the reload token, only when the data differs.</summary>
    /// <returns>True when the data changed.</returns>
    public bool Set(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        lock (_gate)
        {
            if (values.Count == Data.Count
                && values.All(p => Data.TryGetValue(p.Key, out var old) && string.Equals(old, p.Value, StringComparison.Ordinal)))
            {
                return false;
            }

            Data = values.ToDictionary(p => p.Key, string? (p) => p.Value, StringComparer.OrdinalIgnoreCase);
        }

        OnReload();
        return true;
    }
}

/// <summary>The source that gives the one <see cref="FlagsConfigurationProvider"/> of the process.</summary>
internal sealed class FlagsConfigurationSource(FlagsConfigurationProvider provider) : IConfigurationSource
{
    public FlagsConfigurationProvider Provider { get; } = provider;

    public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
}

/// <summary>The configuration of the process around the flags source: the values below it and the sources after it.</summary>
internal sealed class FlagsConfiguration(IConfiguration configuration, FlagsConfigurationProvider provider)
{
    public IConfiguration Configuration { get; } = configuration;

    /// <summary>The providers of the root, or empty when the configuration is not a root.</summary>
    private IReadOnlyList<IConfigurationProvider> Providers =>
        Configuration is IConfigurationRoot root ? [.. root.Providers] : [];

    /// <summary>True when the flags source is in the configuration of the process.</summary>
    public bool HasSource => Providers.Contains(provider);

    /// <summary>The value of the providers below the flags source (the last one that has it), or null.</summary>
    public string? Lower(string key)
    {
        var providers = Providers;
        var index = IndexOf(providers);
        for (var i = (index < 0 ? providers.Count : index) - 1; i >= 0; i--)
        {
            if (providers[i].TryGet(key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>True when a provider below the flags source has a child key under <paramref name="key"/>.</summary>
    public bool LowerHasChildren(string key)
    {
        var providers = Providers;
        var index = IndexOf(providers);
        for (var i = 0; i < (index < 0 ? providers.Count : index); i++)
        {
            if (providers[i].GetChildKeys([], key).Any())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a dynamic key would shadow the configuration (plan 3.4): a provider below the flags
    /// source has a value or a child at <paramref name="key"/>, or a value at a parent of it down to
    /// <paramref name="prefix"/> (a parent that has a value cannot also be a section).
    /// </summary>
    public bool LowerShadows(string key, string prefix)
    {
        if (Lower(key) is not null || LowerHasChildren(key))
        {
            return true;
        }

        for (var parent = ParentOf(key); parent is not null && parent.Length >= prefix.Length; parent = ParentOf(parent))
        {
            if (Lower(parent) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static string? ParentOf(string key)
    {
        var index = key.LastIndexOf(':');
        return index < 0 ? null : key[..index];
    }

    /// <summary>The providers after the flags source that set <paramref name="key"/>.</summary>
    public IEnumerable<string> LaterSetters(string key)
    {
        var providers = Providers;
        var index = IndexOf(providers);
        if (index < 0)
        {
            yield break;
        }

        for (var i = index + 1; i < providers.Count; i++)
        {
            if (providers[i].TryGet(key, out _))
            {
                yield return providers[i].ToString() ?? providers[i].GetType().Name;
            }
        }
    }

    private int IndexOf(IReadOnlyList<IConfigurationProvider> providers)
    {
        for (var i = 0; i < providers.Count; i++)
        {
            if (ReferenceEquals(providers[i], provider))
            {
                return i;
            }
        }

        return -1;
    }
}
