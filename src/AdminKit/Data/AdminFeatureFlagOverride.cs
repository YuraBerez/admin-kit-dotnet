namespace AdminKit.Data;

/// <summary>
/// A row of <c>admin.feature_flag_overrides</c>: the admin value of one feature flag or remote config
/// key (ADR-0014). Only the package <c>AdminKit.FeatureFlags</c> reads and writes it. A reset deletes
/// the row; the history is in the audit log.
/// </summary>
internal sealed class AdminFeatureFlagOverride
{
    /// <summary>The kind of a key that the host declares in code.</summary>
    public const string DeclaredKind = "declared";

    /// <summary>The kind of a key that an admin made at runtime under the dynamic prefix.</summary>
    public const string DynamicKind = "dynamic";

    /// <summary>The longest key.</summary>
    public const int KeyMaxLength = 200;

    /// <summary>The longest reason.</summary>
    public const int ReasonMaxLength = 1000;

    /// <summary>The value types that the check constraint allows.</summary>
    public static readonly string[] ValueTypes = ["bool", "string", "integer", "number", "json"];

    /// <summary>The canonical key: the declared key, or the full dynamic key.</summary>
    public required string Key { get; set; }

    /// <summary><see cref="DeclaredKind"/> or <see cref="DynamicKind"/>.</summary>
    public required string Kind { get; set; }

    /// <summary>The stored schema of a dynamic key as JSON; null for a declared key.</summary>
    public string? ValueSchema { get; set; }

    /// <summary>One of <see cref="ValueTypes"/>.</summary>
    public required string ValueType { get; set; }

    /// <summary>The canonical text of the value.</summary>
    public required string Value { get; set; }

    /// <summary>The reason of the last change.</summary>
    public required string Reason { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The actor ID of the last change, for example an admin ID.</summary>
    public required string UpdatedBy { get; set; }

    /// <summary>The concurrency token: 1 for a new row, one more for each change.</summary>
    public int Version { get; set; }
}
