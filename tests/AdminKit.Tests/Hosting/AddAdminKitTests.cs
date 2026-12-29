using AdminKit.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Hosting;

public sealed class AddAdminKitTests
{
    [Fact]
    public void Second_call_throws()
    {
        var services = new ServiceCollection().AddAdminKit(o => o.UsePostgreSql("Host=localhost")).Services;

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddAdminKit(o => o.UsePostgreSql("Host=localhost")));
        Assert.Contains("more than once", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registers_the_unit_of_work_and_the_options()
    {
        using var provider = new ServiceCollection()
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
            .AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance)
            .AddAdminKit(o =>
            {
                o.UsePostgreSql("Host=localhost");
                o.TotpIssuer = "Example Admin";
            })
            .Services
            .BuildServiceProvider();

        Assert.IsType<AdminUnitOfWork>(provider.GetRequiredService<IAdminUnitOfWork>());
        Assert.Same(provider.GetRequiredService<AdminUnitOfWork>(), provider.GetRequiredService<IAdminUnitOfWork>());
        Assert.Equal("Host=localhost", provider.GetRequiredService<IOptions<AdminKitOptions>>().Value.ConnectionString);
    }

    [Fact]
    public void Options_are_validated()
    {
        using var provider = new ServiceCollection().AddAdminKit(_ => { }).Services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);
    }

    [Fact]
    public void Arguments_are_required()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddAdminKit(null!));
        Assert.Throws<ArgumentNullException>(() => AdminKitServiceCollectionExtensions.AddAdminKit(null!, _ => { }));
    }
}
