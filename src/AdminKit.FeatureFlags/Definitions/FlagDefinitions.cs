using System.Text.Json;

namespace AdminKit;

/// <summary>The properties that every declared key has: the text for the admin page, the group and the client endpoint.</summary>
public abstract class AdminFlagDefinitionBase
{
    internal AdminFlagDefinitionBase()
    {
    }

    /// <summary>A text for the admin page (or a resource key).</summary>
    public string? Description { get; set; }

    /// <summary>The group of the key on the admin page.</summary>
    public string? Group { get; set; }

    /// <summary>
    /// True when the client endpoint (<c>MapAdminKitRemoteConfig</c>) may give the value of this key.
    /// Default false. Mark a key public only when every caller of the endpoint may read it.
    /// </summary>
    public bool Public { get; set; }
}

/// <summary>The description, group and code default of a declared bool flag.</summary>
public sealed class AdminFlagDefinition : AdminFlagDefinitionBase
{
    /// <summary>
    /// The value that the admin page shows when no override and no configuration value exists. It is
    /// not put into the configuration; keep the default of the host in its options class.
    /// </summary>
    public bool? Default { get; set; }
}

/// <summary>The limits and the code default of a declared string key.</summary>
public sealed class AdminStringDefinition : AdminFlagDefinitionBase
{
    /// <summary>The code default. Shown on the page and given by the client endpoint; not put into the configuration.</summary>
    public string? Default { get; set; }

    /// <summary>The most characters of the value, 1 to 16,384. Default 1,000. A value is at most 16 KB as UTF-8.</summary>
    public int? MaxLength { get; set; }

    /// <summary>
    /// A regular expression that the whole value must match (use <c>^</c> and <c>$</c>). A match that
    /// takes more than 100 milliseconds counts as a failure. It comes from the host code, not from an admin.
    /// </summary>
    public string? Pattern { get; set; }
}

/// <summary>The limits and the code default of a declared integer key (a <see cref="long"/>).</summary>
public sealed class AdminIntegerDefinition : AdminFlagDefinitionBase
{
    /// <summary>The code default. Shown on the page and given by the client endpoint; not put into the configuration.</summary>
    public long? Default { get; set; }

    /// <summary>The smallest allowed value, or null.</summary>
    public long? Min { get; set; }

    /// <summary>The largest allowed value, or null.</summary>
    public long? Max { get; set; }
}

/// <summary>The limits and the code default of a declared number key (a <see cref="decimal"/>).</summary>
public sealed class AdminNumberDefinition : AdminFlagDefinitionBase
{
    /// <summary>The code default. Shown on the page and given by the client endpoint; not put into the configuration.</summary>
    public decimal? Default { get; set; }

    /// <summary>The smallest allowed value, or null.</summary>
    public decimal? Min { get; set; }

    /// <summary>The largest allowed value, or null.</summary>
    public decimal? Max { get; set; }
}

/// <summary>The limits, the check and the code default of a declared JSON key.</summary>
public sealed class AdminJsonDefinition : AdminFlagDefinitionBase
{
    /// <summary>
    /// The code default, as one JSON text. Shown on the page and given by the client endpoint. Write the
    /// default of the configuration as one string too: a JSON key with child keys stops the start.
    /// </summary>
    public string? Default { get; set; }

    /// <summary>The most bytes of the value, 1 to 16,384 (the default).</summary>
    public int? MaxBytes { get; set; }

    /// <summary>
    /// A check of the parsed value. Return an error text for the admin, or null when the value is
    /// allowed. A check that throws counts as an error.
    /// </summary>
    public Func<JsonElement, string?>? Validate { get; set; }
}

/// <summary>The settings of the dynamic keys that admins create at runtime (plan 3.4).</summary>
public sealed class AdminDynamicKeysDefinition
{
    /// <summary>
    /// The configuration path under which every dynamic key lives: 1 to 3 segments, default
    /// <c>RemoteConfig</c>. It must not be a declared key, or a parent or a child of one.
    /// </summary>
    public string Prefix { get; set; } = "RemoteConfig";

    /// <summary>The most dynamic keys, 1 to 1,000. Default 200.</summary>
    public int MaxKeys { get; set; } = 200;

    /// <summary>The most bytes of all dynamic values together, 65,536 to 4,194,304. Default 1,048,576 (1 MB).</summary>
    public int MaxTotalBytes { get; set; } = 1024 * 1024;
}
