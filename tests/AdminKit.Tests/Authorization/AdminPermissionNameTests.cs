using AdminKit.Authorization;

namespace AdminKit.Tests.Authorization;

public sealed class AdminPermissionNameTests
{
    [Theory]
    [InlineData("audit.read")]
    [InlineData("roles.manage")]
    [InlineData("users.customer.reset_password")]
    [InlineData("a1.b2")]
    public void Valid_names(string name) => Assert.True(AdminPermissionName.IsValid(name));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("audit")]
    [InlineData("a.b.c.d")]
    [InlineData("Audit.read")]
    [InlineData("audit.Read")]
    [InlineData("1audit.read")]
    [InlineData("audit.1read")]
    [InlineData("audit-log.read")]
    [InlineData("audit..read")]
    [InlineData("audit.read.")]
    [InlineData(".audit.read")]
    [InlineData("audit.*")]
    [InlineData("audit read")]
    public void Names_that_are_not_valid(string? name) => Assert.False(AdminPermissionName.IsValid(name));

    [Fact]
    public void The_limit_is_100_characters()
    {
        var hundred = "a." + new string('b', 98);
        Assert.Equal(100, hundred.Length);
        Assert.True(AdminPermissionName.IsValid(hundred));
        Assert.False(AdminPermissionName.IsValid(hundred + "b"));
    }

    [Theory]
    [InlineData("users.customer.read", "users")]
    [InlineData("roles.manage", "roles")]
    public void The_module_is_the_first_segment(string name, string module) => Assert.Equal(module, AdminPermissionName.ModuleOf(name));
}
