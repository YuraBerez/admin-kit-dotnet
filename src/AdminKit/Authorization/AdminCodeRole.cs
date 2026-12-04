namespace AdminKit.Authorization;

/// <summary>A role declared with <c>o.AddRole(...)</c>.</summary>
internal sealed record AdminCodeRole(string Name, IReadOnlyList<string> Permissions)
{
    /// <summary>The name as <c>roles.normalized_name</c> stores it.</summary>
    public string NormalizedName => Name.ToUpperInvariant();
}

/// <summary>The checks of the code roles on start. Every problem is one error.</summary>
internal static class AdminCodeRoleRules
{
    public const int MaxNameLength = 64;

    private static readonly string[] BuiltInNames =
        [AdminBuiltInRoleIds.SuperAdminName, AdminBuiltInRoleIds.AdminName, AdminBuiltInRoleIds.ManagerName];

    public static IReadOnlyList<string> Validate(IReadOnlyList<AdminCodeRole> roles, AdminPermissionRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(registry);

        var errors = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            var name = role.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Trim().Length != name.Length)
            {
                errors.Add($"The code role name '{name}' is empty or starts or ends with white space.");
            }
            else if (name.Length > MaxNameLength)
            {
                errors.Add($"The code role name '{name}' is longer than {MaxNameLength} characters.");
            }
            else if (BuiltInNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"The code role name '{name}' is reserved for a built-in role.");
            }
            else if (!names.Add(role.NormalizedName))
            {
                errors.Add($"The code role '{name}' is declared more than once (role names compare without case).");
            }

            foreach (var permission in role.Permissions.Distinct(StringComparer.Ordinal))
            {
                switch (registry.Find(permission))
                {
                    case null:
                        errors.Add($"The code role '{name}' names the permission '{permission}', which is not registered.");
                        break;
                    case { SuperAdminOnly: true }:
                        errors.Add($"The code role '{name}' names the permission '{permission}', which is for SuperAdmin only.");
                        break;
                }
            }
        }

        return errors;
    }
}
