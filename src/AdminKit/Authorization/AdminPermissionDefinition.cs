namespace AdminKit.Authorization;

/// <summary>A registered permission. Built-in modules and (with #7) <c>AddPermission</c> declare them.</summary>
/// <param name="Name">The name, <c>&lt;module&gt;[.&lt;scope&gt;].&lt;action&gt;</c>, for example <c>roles.manage</c>.</param>
/// <param name="ModuleId">The module ID; it must equal the first segment of the name.</param>
/// <param name="Description">A resource key or a text; shown in the role editor.</param>
/// <param name="GrantTo">The built-in roles that get it. SuperAdmin always does.</param>
/// <param name="Sensitive">True when it needs a session that passed a multi-factor step.</param>
/// <param name="SuperAdminOnly">True when no custom or code role can hold it (built-in modules only).</param>
internal sealed record AdminPermissionDefinition(
    string Name,
    string ModuleId,
    string Description,
    AdminBuiltInRoles GrantTo = AdminBuiltInRoles.None,
    bool Sensitive = false,
    bool SuperAdminOnly = false)
{
    /// <summary>A text for <c>{0}</c> in the description (for example the user type name), or null.</summary>
    public string? DescriptionArgument { get; init; }

    /// <summary>The resource type of <see cref="DescriptionArgument"/>; null shows it as it is.</summary>
    public Type? DescriptionArgumentStrings { get; init; }
}
