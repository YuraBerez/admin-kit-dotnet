using AdminKit.Shell;

namespace AdminKit.Tests.Shell;

public sealed class DashboardTests : ShellTestContext
{
    [Fact]
    public void Renders_the_title_the_empty_state_and_the_version()
    {
        var dashboard = Render<Dashboard>();

        Assert.Equal("Dashboard", dashboard.Find("h1").TextContent.Trim());
        Assert.Contains("No widgets yet.", dashboard.Markup, StringComparison.Ordinal);
        Assert.Equal($"AdminKit {AdminKitInfo.Version}", dashboard.Find(".adminkit-version").TextContent.Trim());
        Assert.False(string.IsNullOrWhiteSpace(AdminKitInfo.Version));
    }
}
