using AdminKit.Hosting;

namespace AdminKit.Tests.Hosting;

public sealed class AdminKitPathTests
{
    [Theory]
    [InlineData("/admin")]
    [InlineData("/back-office")]
    [InlineData("/internal/admin")]
    public void Valid_prefixes_pass(string prefix) => Assert.Null(AdminKitPath.Validate(prefix));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("admin")]
    [InlineData("/")]
    [InlineData("/admin/")]
    [InlineData("//admin")]
    [InlineData("/admin//x")]
    [InlineData("/{admin}")]
    [InlineData("/admin}")]
    [InlineData("/admin*")]
    [InlineData("/admin?x=1")]
    [InlineData("/admin#x")]
    public void Prefixes_that_are_not_valid_fail(string prefix) => Assert.NotNull(AdminKitPath.Validate(prefix));

    [Fact]
    public void Map_records_the_prefix_once()
    {
        var path = new AdminKitPath();
        Assert.False(path.IsMapped);

        path.SetMapped("/admin");

        Assert.True(path.IsMapped);
        Assert.Equal("/admin", path.Prefix);
        var ex = Assert.Throws<InvalidOperationException>(() => path.SetMapped("/other"));
        Assert.Contains("more than once", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("_framework/blazor.web.js", true)]
    [InlineData("/_framework/blazor.web.js", true)]
    [InlineData("_framework/blazor.web.xmryko9e6j.js.gz", true)]
    [InlineData("_framework/blazor.server.js", false)]
    [InlineData("_framework/dotnet.js", false)]
    [InlineData("_framework/blazor.boot.json", false)]
    [InlineData("_framework/App.wasm", false)]
    [InlineData("_content/AdminKit/adminkit.css", true)]
    [InlineData("index.html", false)]
    [InlineData("_content/Other/site.css", false)]
    [InlineData("_content/AdminKitExtra/x.css", false)]
    [InlineData(null, false)]
    public void Only_framework_and_AdminKit_assets_are_anonymous(string? route, bool anonymous) =>
        Assert.Equal(anonymous, AdminKit.Hosting.AdminKitBranch.IsAdminKitAsset(route));
}
