using AdminKit.Security;

namespace AdminKit.Tests.Authorization;

public sealed class AdminPermissionAttributeTests
{
    [Fact]
    public void Permission_attribute_uses_the_AdminKit_policy_and_scheme_and_one_requirement()
    {
        var attribute = new AdminPermissionAttribute("roles.manage");

        Assert.Equal(AdminKitAuthentication.Policy, attribute.Policy);
        Assert.Equal(AdminKitAuthentication.Scheme, attribute.AuthenticationSchemes);
        Assert.Null(attribute.Roles);
        var requirement = Assert.IsType<AdminPermissionRequirement>(Assert.Single(attribute.GetRequirements()));
        Assert.Equal("roles.manage", requirement.Permission);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Permission_attribute_needs_a_name(string name) =>
        Assert.Throws<ArgumentException>(() => new AdminPermissionAttribute(name));

    [Fact]
    public void Any_admin_attribute_uses_the_AdminKit_policy_and_scheme()
    {
        var attribute = new AdminAnyAdminAttribute();

        Assert.Equal(AdminKitAuthentication.Policy, attribute.Policy);
        Assert.Equal(AdminKitAuthentication.Scheme, attribute.AuthenticationSchemes);
    }

    [Fact]
    public void Forbidden_exception_keeps_the_permission_and_the_reason()
    {
        var ex = new AdminForbiddenException("roles.manage", AdminForbiddenReason.MfaRequired);

        Assert.Equal("roles.manage", ex.Permission);
        Assert.Equal(AdminForbiddenReason.MfaRequired, ex.Reason);
        Assert.Contains("roles.manage", ex.Message, StringComparison.Ordinal);
    }
}
