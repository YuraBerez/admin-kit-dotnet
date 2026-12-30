namespace AdminKit.FeatureFlags.Mcp;

/// <summary>
/// The <c>data</c> of the feature flag tools. The rule of every field: a number, a boolean, a flag key, a flag
/// value (data, capped), or a code from a fixed list. No text of <see cref="FlagsService"/>, a validator, a rule
/// or an exception is copied into a result.
/// </summary>
internal sealed class FlagIssueData
{
    /// <summary><c>rule_error</c> or <c>rule_warning</c>.</summary>
    public required string Code { get; init; }
}

/// <summary>One flag on the list: a declared key or a dynamic key.</summary>
internal sealed class FlagRowData
{
    public required string Key { get; init; }

    public bool? KeyTruncated { get; init; }

    /// <summary>The value type; unknown for a dynamic row whose stored schema is not valid.</summary>
    public FlagValueType? Type { get; init; }

    public string? Value { get; init; }

    public bool? ValueTruncated { get; init; }

    public required FlagSource Source { get; init; }

    /// <summary>The version for <c>expected_version</c>; 0 when the key has no stored row.</summary>
    public required int Version { get; init; }

    /// <summary>True when the table has a row for the key (an ignored row too: see <see cref="Ignored"/>).</summary>
    public required bool HasOverride { get; init; }

    public bool? Dynamic { get; init; }

    public string? ConfigurationValue { get; init; }

    public bool? ConfigurationValueTruncated { get; init; }

    /// <summary>Why the stored row is not applied, or null.</summary>
    public FlagIgnoreCause? Ignored { get; init; }

    public required List<FlagIssueData> Issues { get; init; }

    public int? IssuesTotal { get; init; }
}

/// <summary>A stored row whose key no declaration names.</summary>
internal sealed class FlagNotDeclaredData
{
    public required string Key { get; init; }

    public bool? KeyTruncated { get; init; }

    public required int Version { get; init; }

    public required FlagIgnoreCause Cause { get; init; }
}

/// <summary>The dynamic keys on the list.</summary>
internal sealed class FlagDynamicData
{
    public required bool Enabled { get; init; }

    public required int Count { get; init; }
}

/// <summary>The <c>data</c> of <c>list_feature_flags</c>: one page, in key order.</summary>
internal sealed class FlagListData
{
    public required List<FlagRowData> Flags { get; init; }

    /// <summary>The <c>after_key</c> of the next page, or null on the last page.</summary>
    public string? NextAfterKey { get; init; }

    public required int Total { get; init; }

    public required bool OverridesReadable { get; init; }

    public required List<FlagNotDeclaredData> NotDeclared { get; init; }

    public required int NotDeclaredTotal { get; init; }

    public required FlagDynamicData Dynamic { get; init; }
}

/// <summary>The status of a set or a reset.</summary>
internal enum FlagToolStatus
{
    Succeeded,
    Preview,
    Invalid,
    Conflict,
    NotFound,
    NeedsConfirmation,
    Rejected,
}

/// <summary>A value and its source, before or after a change.</summary>
internal sealed class FlagValueData
{
    public string? Value { get; init; }

    public bool? ValueTruncated { get; init; }

    public required FlagSource Source { get; init; }
}

/// <summary>The <c>data</c> of <c>set_feature_flag</c> and <c>reset_feature_flag</c>.</summary>
internal sealed class FlagWriteData
{
    public required FlagToolStatus Status { get; init; }

    public required string Key { get; init; }

    /// <summary>A code of <see cref="FlagChangeCodes"/>, for a status that is not <c>succeeded</c> or <c>preview</c>.</summary>
    public string? Code { get; init; }

    public int? WarningCount { get; init; }

    public FlagValueData? Before { get; init; }

    public FlagValueData? After { get; init; }
}
