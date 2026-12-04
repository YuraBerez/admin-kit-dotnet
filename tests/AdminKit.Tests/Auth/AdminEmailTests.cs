using AdminKit.Auth;

namespace AdminKit.Tests.Auth;

public sealed class AdminEmailTests
{
    [Theory]
    [InlineData("owner@example.com", true)]
    [InlineData(" owner+admin@example.com ", true)]
    [InlineData("owner", false)]
    [InlineData("Owner <owner@example.com>", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValid_accepts_one_plain_address(string? email, bool valid)
    {
        Assert.Equal(valid, AdminEmail.IsValid(email));
    }

    [Fact]
    public void Normalize_trims_and_uses_upper_case()
    {
        Assert.Equal("OWNER@EXAMPLE.COM", AdminEmail.Normalize("  Owner@Example.com "));
    }
}
