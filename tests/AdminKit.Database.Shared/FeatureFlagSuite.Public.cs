using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.Database.Tests;

/// <summary>The public catalog and rule evaluator in a real host (issue 105): what DI resolves in a web host and in a worker.</summary>
public abstract partial class FeatureFlagSuite
{
    [Fact]
    public async Task A_web_host_resolves_the_catalog_and_the_evaluator()
    {
        using var host = await FlagsHostAsync();

        var catalog = host.Get<IAdminFeatureFlagCatalog>();
        var evaluator = host.Get<IAdminFeatureFlagRuleEvaluator>();

        Assert.Equal(["Checkout:NewFlow", "Search:Suggestions"], catalog.Flags.Select(f => f.Key));
        Assert.Equal([typeof(CheckoutOptions)], catalog.LiveOptionsTypes);
        var result = await evaluator.EvaluateAsync("Checkout:NewFlow", "true", new ConfigurationBuilder().Build());
        Assert.Equal(["Checkout:NewFlow needs Search:Suggestions to be on."], result.Errors);
        Assert.True((await evaluator.EvaluateAsync("Checkout:NewFlow", "true", host.Get<IConfiguration>())).IsAllowed);
    }

    [Fact]
    public async Task A_worker_resolves_the_catalog_and_has_no_evaluator()
    {
        using var web = await FlagsHostAsync();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddAdminKitFeatureFlagReader(builder.Configuration, o => database.Use(o, web.ConnectionString), Declare);
        using var worker = builder.Build();

        Assert.Equal(2, worker.Services.GetRequiredService<IAdminFeatureFlagCatalog>().Flags.Count);
        Assert.Null(worker.Services.GetService<IAdminFeatureFlagRuleEvaluator>());
    }
}
