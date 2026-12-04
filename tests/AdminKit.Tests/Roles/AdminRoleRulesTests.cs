using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Roles;
using AdminKit.Tests.Authorization;

namespace AdminKit.Tests.Roles;

/// <summary>The pure rules of role management (E2, E3, E4 to E7, E8, E11) as decision tables.</summary>
public sealed class AdminRoleRulesTests
{
    private static readonly AdminPermissionRegistry Registry = EvaluatorKit.TestRegistry();

    [Theory]
    [InlineData(AdminRoleKinds.Custom, false, true, true)]
    [InlineData(AdminRoleKinds.BuiltIn, false, false, false)]
    [InlineData(AdminRoleKinds.Code, false, false, false)]
    [InlineData(AdminRoleKinds.Code, true, false, true)]
    public void E2_only_custom_roles_are_edited_and_only_custom_or_removed_code_roles_are_deleted(string kind, bool removedFromCode, bool edit, bool delete)
    {
        DateTimeOffset? removedAt = removedFromCode ? DateTimeOffset.UnixEpoch : null;

        Assert.Equal(edit, AdminRoleRules.CanEdit(kind));
        Assert.Equal(delete, AdminRoleRules.CanDelete(kind, removedAt));
    }

    [Fact]
    public void E3_registered_permissions_pass() =>
        Assert.Null(AdminRoleRules.CheckPermissions([EvaluatorKit.Read, EvaluatorKit.Secret], Registry));

    [Theory]
    [InlineData("test.unknown", nameof(AdminRoleError.UnknownPermission))]
    [InlineData("", nameof(AdminRoleError.UnknownPermission))]
    [InlineData(AdminKitPermissions.RolesManage, nameof(AdminRoleError.SuperAdminOnlyPermission))]
    [InlineData(AdminKitPermissions.AdminsManage, nameof(AdminRoleError.SuperAdminOnlyPermission))]
    public void E3_an_unknown_or_SuperAdmin_only_permission_is_rejected(string permission, string error)
    {
        var ex = AdminRoleRules.CheckPermissions([EvaluatorKit.Read, permission], Registry);

        Assert.NotNull(ex);
        Assert.Equal(Enum.Parse<AdminRoleError>(error), ex.Error);
        Assert.Equal(permission, ex.Detail);
    }

    [Theory]
    [InlineData(new string[0], null)]
    [InlineData(new[] { EvaluatorKit.Read }, null)]
    [InlineData(new[] { EvaluatorKit.Read, EvaluatorKit.Write }, null)]
    [InlineData(new[] { EvaluatorKit.Read, EvaluatorKit.Secret }, EvaluatorKit.Secret)]
    [InlineData(new[] { EvaluatorKit.Secret, EvaluatorKit.ManagerRead }, EvaluatorKit.ManagerRead)]
    public void E4_to_E7_a_set_must_be_a_subset_of_the_caller_set(string[] set, string? missing)
    {
        var caller = new HashSet<string>([EvaluatorKit.Read, EvaluatorKit.Write], StringComparer.Ordinal);

        Assert.Equal(missing, AdminRoleRules.FirstMissing(set, caller));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public void E8_only_a_SuperAdmin_adds_or_removes_the_SuperAdmin_role(bool callerIsSuperAdmin, bool superAdminChanges, bool allowed)
    {
        Guid[] changed = superAdminChanges ? [AdminBuiltInRoleIds.Admin, AdminBuiltInRoleIds.SuperAdmin] : [AdminBuiltInRoleIds.Admin];

        Assert.Equal(allowed, AdminRoleRules.CanChangeSuperAdmin(callerIsSuperAdmin, changed));
    }

    [Theory]
    [InlineData("Support", "Support")]
    [InlineData("  Billing desk  ", "Billing desk")]
    [InlineData("a", "a")]
    public void E11_a_valid_name_is_trimmed(string name, string expected)
    {
        Assert.Null(AdminRoleRules.CheckName(name, ["Auditor"], out var trimmed));
        Assert.Equal(expected, trimmed);
    }

    [Fact]
    public void E11_a_name_of_64_characters_is_allowed_and_65_is_not()
    {
        Assert.Null(AdminRoleRules.CheckName(new string('a', 64), [], out _));
        Assert.Equal(AdminRoleError.NameTooLong, AdminRoleRules.CheckName(new string('a', 65), [], out _)?.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void E11_an_empty_name_is_rejected(string? name) =>
        Assert.Equal(AdminRoleError.NameEmpty, AdminRoleRules.CheckName(name, [], out _)?.Error);

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("superadmin")]
    [InlineData(" ADMIN ")]
    [InlineData("manager")]
    [InlineData("auditor")]
    [InlineData("AUDITOR")]
    public void E11_built_in_and_declared_code_role_names_are_reserved_in_any_case(string name) =>
        Assert.Equal(AdminRoleError.NameReserved, AdminRoleRules.CheckName(name, ["Auditor"], out _)?.Error);

    [Fact]
    public void The_effective_set_of_a_stored_role_drops_unknown_and_SuperAdmin_only_permissions() =>
        Assert.Equal(
            [EvaluatorKit.Read],
            AdminRoleRules.Effective([EvaluatorKit.Read, "test.removed", AdminKitPermissions.RolesManage], Registry).Order(StringComparer.Ordinal));
}
