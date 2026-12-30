using AdminKit.ToolSources;

namespace AdminKit.FeatureFlags.Mcp;

/// <summary>The feature flag tools of the MCP endpoint (ADR-0024, amendment "Tool sources and flag tools"). No reference to the MCP package or the SDK.</summary>
internal sealed class FlagsMcpToolSource : IAdminMcpToolSource
{
    /// <summary>The group of the tools: the host opt-in is <c>FeatureFlags.AllowWrites</c>.</summary>
    public const string Group = "feature_flags";

    private const string WriteSafety =
        " Set confirm_warnings to true only after the user agreed to the warnings of the change. "
        + "Do not repeat a call that returned conflict: read the flag again with list_feature_flags and ask the user first. "
        + "Each call, a preview too, counts against the write limit of the token.";

    public IReadOnlyList<AdminMcpToolDefinition> Tools { get; } =
    [
        new(
            "list_feature_flags",
            "List the feature flags of this admin, in key order: key, type, effective value, where the value comes from, version, "
            + "and the codes of the rule issues. Version 0 and has_override = false mean that the key has no stored row. "
            + "expected_version of set_feature_flag and reset_feature_flag is the version of this list. A page has at most 100 flags; "
            + "pass next_after_key as after_key to get the next page. Long values are cut and marked.",
            AdminMcpToolAccess.Read,
            Group,
            FlagsPermissions.View,
            [
                new AdminMcpToolParameter("limit", AdminMcpParameterType.Integer, "The most flags in the page.", Required: false) { Minimum = 1, Maximum = FlagsMcpTools.MaxPage },
                new AdminMcpToolParameter("after_key", AdminMcpParameterType.String, "Give the flags after this key (next_after_key of the page before).", Required: false) { MinLength = 1, MaxLength = FlagKeys.MaxLength },
            ],
            typeof(FlagListData),
            FlagsMcpTools.ListAsync),
        new(
            "set_feature_flag",
            "Preview or change the override of one feature flag. With confirm = false nothing is written and the result shows the value before and after. "
            + "With confirm = true the change is written. Needs expected_version (the version from list_feature_flags; 0 when the key has no stored row) and a reason. "
            + "The result has a status and a code, never free text." + WriteSafety,
            AdminMcpToolAccess.Write,
            Group,
            FlagsPermissions.Manage,
            [
                new AdminMcpToolParameter("key", AdminMcpParameterType.String, "The key of the flag.") { MinLength = 1, MaxLength = FlagKeys.MaxLength },
                new AdminMcpToolParameter("value", AdminMcpParameterType.String, "The new value as text, in the form of the type of the flag.") { MaxLength = 4096, LengthUnit = AdminMcpLengthUnit.Utf8Bytes },
                new AdminMcpToolParameter("expected_version", AdminMcpParameterType.Integer, "The version of the flag from list_feature_flags; 0 when it has no stored row.") { Minimum = 0, Maximum = int.MaxValue },
                new AdminMcpToolParameter("reason", AdminMcpParameterType.String, "Why the value changes (1 to 1000 characters). It goes into the audit log.") { MinLength = 1, MaxLength = FlagsService.ReasonMaxLength },
                new AdminMcpToolParameter("confirm", AdminMcpParameterType.Boolean, "false: preview only. true: write the change."),
                new AdminMcpToolParameter("confirm_warnings", AdminMcpParameterType.Boolean, "true: accept the warnings of the change. Default false.", Required: false),
            ],
            typeof(FlagWriteData),
            FlagsMcpTools.SetAsync),
        new(
            "reset_feature_flag",
            "Preview or remove the override of one feature flag, so the value comes from the configuration again. With confirm = false nothing is written and the result shows the value before and after. "
            + "With confirm = true the override is removed. Needs expected_version (the version from list_feature_flags) and a reason. "
            + "The result has a status and a code, never free text." + WriteSafety,
            AdminMcpToolAccess.Write,
            Group,
            FlagsPermissions.Manage,
            [
                new AdminMcpToolParameter("key", AdminMcpParameterType.String, "The key of the flag.") { MinLength = 1, MaxLength = FlagKeys.MaxLength },
                new AdminMcpToolParameter("expected_version", AdminMcpParameterType.Integer, "The version of the flag from list_feature_flags.") { Minimum = 0, Maximum = int.MaxValue },
                new AdminMcpToolParameter("reason", AdminMcpParameterType.String, "Why the override is removed (1 to 1000 characters). It goes into the audit log.") { MinLength = 1, MaxLength = FlagsService.ReasonMaxLength },
                new AdminMcpToolParameter("confirm", AdminMcpParameterType.Boolean, "false: preview only. true: remove the override."),
                new AdminMcpToolParameter("confirm_warnings", AdminMcpParameterType.Boolean, "true: accept the warnings of the change. Default false.", Required: false),
            ],
            typeof(FlagWriteData),
            FlagsMcpTools.ResetAsync),
    ];
}
