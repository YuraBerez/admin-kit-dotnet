using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Pipeline;

/// <summary>Start failures of the pipeline setup.</summary>
public sealed class MapValidationTests
{
    [Fact]
    public void UseAuthorization_before_MapAdminKit_stops_the_start()
    {
        using var host = PipelineHost.Create("auth-before");

        var ex = Assert.Throws<InvalidOperationException>(() => host.CreateClient());
        Assert.Contains("before app.UseAuthorization()", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddAdminKit_without_MapAdminKit_stops_the_start()
    {
        // A WebApplication without WebApplicationFactory: a factory host that fails in a hosted
        // service can be disposed by its entry point before the factory sees the exception.
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAdminKit(o =>
        {
            o.UsePostgreSql("Host=localhost;Database=unused");
            o.TotpIssuer = "AdminKit Test";
            o.AllowUnpersistedDataProtectionKeys = true;
        });
        await using var app = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync());
        Assert.Contains("Call app.MapAdminKit(", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MapAdminKit_twice_stops_the_start()
    {
        using var host = PipelineHost.Create("map-twice");

        var ex = Assert.Throws<InvalidOperationException>(() => host.CreateClient());
        Assert.Contains("more than once", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_prefix_that_is_not_valid_stops_the_start()
    {
        using var host = PipelineHost.Create("plain", prefix: "admin/");

        var ex = Assert.Throws<ArgumentException>(() => host.CreateClient());
        Assert.Contains("must start with '/'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_prefix_works()
    {
        await using var host = PipelineHost.Create("plain", prefix: "/back-office");
        using var client = host.Client();

        using var response = await client.GetAsync("/back-office/");

        PipelineHost.AssertLoginRedirect(response, "/back-office/login", "/back-office/");
    }
}
