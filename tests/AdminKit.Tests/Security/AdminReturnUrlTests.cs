using AdminKit.Security;
using Microsoft.AspNetCore.Http;

namespace AdminKit.Tests.Security;

public sealed class AdminReturnUrlTests
{
    [Theory]
    [InlineData("/admin", "/admin")]
    [InlineData("/admin/", "/admin/")]
    [InlineData("/admin/users?x=1", "/admin/users?x=1")]
    [InlineData("/admin?x=1", "/admin?x=1")]
    public void A_local_admin_path_is_kept(string value, string expected) =>
        Assert.Equal(expected, AdminReturnUrl.Resolve(value, new PathString("/admin")));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/admin/..%2F..%2Fx")]
    [InlineData("/admin/../x")]
    [InlineData("/admin/%2E%2E/x")]
    [InlineData("/admin/./x")]
    [InlineData("/admin//evil.example")]
    [InlineData("/admin/%2F%2Fevil.example")]
    [InlineData("/admin/%5Cevil")]
    [InlineData("https://evil.example")]
    [InlineData("https://evil.example/admin/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/other")]
    [InlineData("/administrator")]
    [InlineData("/admin%2F%2Fevil")]
    [InlineData("/admin/x\u0001")]
    [InlineData("/admin/x%0D%0ALocation:%20https://evil.example")]
    public void Every_other_value_gives_the_dashboard(string? value) =>
        Assert.Equal("/admin/", AdminReturnUrl.Resolve(value, new PathString("/admin")));

    [Theory]
    [InlineData("/app/admin/users", "/app/admin/users")]
    [InlineData("/admin/users", "/app/admin/")]
    [InlineData("/app/other", "/app/admin/")]
    public void A_host_path_base_is_part_of_the_admin_base(string value, string expected) =>
        Assert.Equal(expected, AdminReturnUrl.Resolve(value, new PathString("/app/admin")));
}
