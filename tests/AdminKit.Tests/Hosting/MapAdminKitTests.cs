using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Hosting;

public sealed class MapAdminKitTests
{
    [Fact]
    public void Without_AddAdminKit_it_throws()
    {
        var app = WebApplication.CreateBuilder().Build();

        var ex = Assert.Throws<InvalidOperationException>(() => app.MapAdminKit());
        Assert.Contains("services.AddAdminKit(", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("/admin/")]
    [InlineData("/")]
    public void A_prefix_that_is_not_valid_throws(string prefix)
    {
        var app = Build();

        Assert.Throws<ArgumentException>(() => app.MapAdminKit(prefix));
    }

    [Fact]
    public void After_UseAuthorization_it_throws()
    {
        var app = Build();
        app.UseAuthorization();

        var ex = Assert.Throws<InvalidOperationException>(() => app.MapAdminKit());
        Assert.Contains("before app.UseAuthorization()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Arguments_are_required()
    {
        Assert.Throws<ArgumentNullException>(() => AdminKitApplicationBuilderExtensions.MapAdminKit(null!));
        Assert.Throws<ArgumentNullException>(() => Build().MapAdminKit(null!));
    }

    private static WebApplication Build()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAdminKit(o => o.UsePostgreSql("Host=localhost"));
        return builder.Build();
    }
}
