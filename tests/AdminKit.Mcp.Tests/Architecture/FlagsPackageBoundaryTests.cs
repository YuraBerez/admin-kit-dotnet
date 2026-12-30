using AdminKit.FeatureFlags;
using AdminKit.FeatureFlags.Mcp;

namespace AdminKit.Mcp.Tests.Architecture;

/// <summary>The flags package offers its tools as data: it does not reference the MCP package or the SDK.</summary>
public sealed class FlagsPackageBoundaryTests
{
    [Fact]
    public void The_flags_assembly_references_neither_the_MCP_package_nor_the_SDK_nor_the_AI_abstractions()
    {
        var references = typeof(FlagsMcpToolSource).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.DoesNotContain(references, n => n.StartsWith("AdminKit.Mcp", StringComparison.Ordinal));
        Assert.DoesNotContain(references, n => n.StartsWith("ModelContextProtocol", StringComparison.Ordinal));
        Assert.DoesNotContain(references, n => n.StartsWith("Microsoft.Extensions.AI", StringComparison.Ordinal));
        Assert.Contains("AdminKit", references);
    }

    [Fact]
    public void The_flags_project_file_has_no_reference_to_the_MCP_package_or_the_SDK()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AdminKit.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var project = File.ReadAllText(Path.Combine(directory.FullName, "src", "AdminKit.FeatureFlags", "AdminKit.FeatureFlags.csproj"));

        Assert.DoesNotContain("AdminKit.Mcp\\", project, StringComparison.Ordinal);
        Assert.DoesNotContain("AdminKit.Mcp.csproj", project, StringComparison.Ordinal);
        Assert.DoesNotContain("ModelContextProtocol", project, StringComparison.Ordinal);
    }

    [Fact]
    public void AddFeatureFlags_registers_the_source_once_and_the_core_contract_is_internal()
    {
        var services = new ServiceCollection();
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddFeatureFlags(new Microsoft.Extensions.Configuration.ConfigurationBuilder(), f => f.AddFlag("Checkout:NewFlow"));

        Assert.Single(services, d => d.ServiceType == typeof(AdminKit.ToolSources.IAdminMcpToolSource) && d.ImplementationType == typeof(FlagsMcpToolSource));
        Assert.False(typeof(AdminKit.ToolSources.IAdminMcpToolSource).IsPublic);
        Assert.False(typeof(AdminKit.ToolSources.AdminMcpToolDefinition).IsPublic);
    }

    [Theory]
    [InlineData("", 1024, "", false)]
    [InlineData("abc", 3, "abc", false)]
    [InlineData("abcd", 3, "abc", true)]
    [InlineData("a\U0001F600", 4, "a", true)]
    [InlineData("a\U0001F600", 5, "a\U0001F600", false)]
    [InlineData("€€€", 7, "€€", true)]
    [InlineData("éé", 3, "é", true)]
    public void A_value_is_cut_on_a_character_boundary_by_UTF8_bytes(string text, int maxBytes, string expected, bool truncated)
    {
        var (cut, was) = FlagsMcpTools.Cap(text, maxBytes);

        Assert.Equal((expected, truncated), (cut, was));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(cut!) <= maxBytes);
    }

    [Fact]
    public void A_null_value_is_not_cut()
    {
        Assert.Equal((null, false), FlagsMcpTools.Cap(null, 10));
    }
}
