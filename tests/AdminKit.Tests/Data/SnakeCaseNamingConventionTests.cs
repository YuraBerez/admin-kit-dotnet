using AdminKit.Data;

namespace AdminKit.Tests.Data;

public sealed class SnakeCaseNamingConventionTests
{
    [Theory]
    [InlineData("Settings", "settings")]
    [InlineData("UpdatedAt", "updated_at")]
    [InlineData("PK_Settings", "pk_settings")]
    [InlineData("IX_AdminRoles_RoleId", "ix_admin_roles_role_id")]
    [InlineData("IPAddress", "ip_address")]
    [InlineData("Totp2Secret", "totp2_secret")]
    [InlineData("key", "key")]
    [InlineData("already_snake", "already_snake")]
    public void Converts_names(string name, string expected)
    {
        Assert.Equal(expected, SnakeCaseNamingConvention.ToSnakeCase(name));
    }
}
