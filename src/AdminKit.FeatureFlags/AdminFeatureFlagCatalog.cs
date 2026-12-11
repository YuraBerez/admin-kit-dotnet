namespace AdminKit;

/// <summary>The value type of a declared feature flag.</summary>
public enum AdminFeatureFlagValueType
{
    /// <summary>A true or false value.</summary>
    Bool,

    /// <summary>A text.</summary>
    Text,

    /// <summary>A whole number.</summary>
    WholeNumber,

    /// <summary>A decimal number.</summary>
    DecimalNumber,

    /// <summary>A JSON value.</summary>
    Json,
}

/// <summary>A feature flag that the host declared with <c>AddFeatureFlags</c>. Read-only.</summary>
public sealed class AdminFeatureFlagInfo
{
    internal AdminFeatureFlagInfo(string key, AdminFeatureFlagValueType valueType, bool isPublic, string? description, string? group, string? defaultValue)
    {
        Key = key;
        ValueType = valueType;
        IsPublic = isPublic;
        Description = description;
        Group = group;
        DefaultValue = defaultValue;
    }

    /// <summary>The key, as the host declared it.</summary>
    public string Key { get; }

    /// <summary>The value type.</summary>
    public AdminFeatureFlagValueType ValueType { get; }

    /// <summary>True when the client endpoint may give the value.</summary>
    public bool IsPublic { get; }

    /// <summary>The text for the admin page, or null.</summary>
    public string? Description { get; }

    /// <summary>The group on the admin page, or null.</summary>
    public string? Group { get; }

    /// <summary>The code default as text, or null when the flag has none.</summary>
    public string? DefaultValue { get; }
}

/// <summary>The settings of the dynamic keys, when the host allowed them with <c>AllowDynamicKeys</c>.</summary>
public sealed class AdminFeatureFlagDynamicKeysInfo
{
    internal AdminFeatureFlagDynamicKeysInfo(string prefix, int maxKeys, int maxTotalBytes)
    {
        Prefix = prefix;
        MaxKeys = maxKeys;
        MaxTotalBytes = maxTotalBytes;
    }

    /// <summary>The configuration path that every dynamic key is under.</summary>
    public string Prefix { get; }

    /// <summary>The most dynamic keys.</summary>
    public int MaxKeys { get; }

    /// <summary>The most bytes of all dynamic values together.</summary>
    public int MaxTotalBytes { get; }
}

/// <summary>
/// A read-only view of the feature flags that the host declared. Get it from DI to test the
/// declarations of a host without reflection. It changes nothing. A host must not implement this
/// interface: members may be added in a minor version.
/// </summary>
public interface IAdminFeatureFlagCatalog
{
    /// <summary>The declared flags in the order of the builder.</summary>
    IReadOnlyList<AdminFeatureFlagInfo> Flags { get; }

    /// <summary>The types that the host registered with <c>AddLiveOptions</c>.</summary>
    IReadOnlyList<Type> LiveOptionsTypes { get; }

    /// <summary>The settings of the dynamic keys, or null when the host did not allow them.</summary>
    AdminFeatureFlagDynamicKeysInfo? DynamicKeys { get; }

    /// <summary>Finds a declared flag. The key is not case-sensitive.</summary>
    /// <param name="key">A key.</param>
    /// <returns>The flag, or null when the key is not declared.</returns>
    AdminFeatureFlagInfo? Find(string key);
}
