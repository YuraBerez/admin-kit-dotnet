namespace AdminKit.Tests;

public sealed class AdminKitVersionTests : BunitContext
{
    [Fact]
    public void Renders_the_package_version()
    {
        var component = Render<AdminKitVersion>();

        var span = component.Find("span.adminkit-version");
        Assert.Equal($"AdminKit {AdminKitVersion.Version}", span.TextContent);
        Assert.False(string.IsNullOrWhiteSpace(AdminKitVersion.Version));
    }
}
