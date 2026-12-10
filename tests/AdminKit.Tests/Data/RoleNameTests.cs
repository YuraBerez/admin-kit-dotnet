using AdminKit.Data;

namespace AdminKit.Tests.Data;

public sealed class RoleNameTests
{
    [Theory]
    [InlineData("runtime")]
    [InlineData("Runtime Role")]
    [InlineData("x\"; DROP TABLE admin.settings; --")]
    [InlineData("app_pg_reader")]
    [InlineData("r23456789012345678901234567890123456789012345678901234567890123")]
    public void Allows_other_names(string role)
    {
        Assert.Null(RoleName.Validate(role));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("Public")]
    [InlineData("pg_read_all_data")]
    [InlineData("PG_monitor")]
    [InlineData("r234567890123456789012345678901234567890123456789012345678901234")]
    [InlineData("rôle_ééééééééééééééééééééééééééééééééééééééééééééééééééééé")]
    public void Rejects_empty_public_and_system_roles(string? role)
    {
        Assert.NotNull(RoleName.Validate(role));
    }
}
