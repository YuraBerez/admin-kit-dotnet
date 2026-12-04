using AdminKit.Authorization;
using AdminKit.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Authorization;

public sealed class StartValidationTests
{
    [Fact]
    public void A_bad_permission_or_page_fails_the_options_validation_with_every_error()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => { o.UseNpgsql("Host=localhost;Database=unused"); o.TotpIssuer = "Example Admin"; });
        services.AddSingleton(new AdminKitTestModule(typeof(ReadPage).Assembly, [new("Bad", "bad", "x"), .. EvaluatorKit.TestPermissions]));
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);

        Assert.Contains(ex.Failures, f => f.Contains("'Bad' is not valid", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains(typeof(NoRulePage).FullName!, StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains(typeof(ModuleAnyAdminPage).FullName!, StringComparison.Ordinal));
    }

    [Fact]
    public void The_registry_without_a_module_is_valid_and_the_services_resolve()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o => { o.UseNpgsql("Host=localhost;Database=unused"); o.TotpIssuer = "Example Admin"; });
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);
        Assert.Empty(provider.GetRequiredService<AdminPermissionRegistry>().Errors);
        using var scope = provider.CreateScope();
        Assert.IsType<AdminAuthorization>(scope.ServiceProvider.GetRequiredService<IAdminAuthorization>());
    }
}
