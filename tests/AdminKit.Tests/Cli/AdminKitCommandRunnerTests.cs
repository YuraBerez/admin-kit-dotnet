using AdminKit.Cli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.Tests.Cli;

// Cases that end before any database access. The database cases are integration tests.
public sealed class AdminKitCommandRunnerTests : IDisposable
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    [Fact]
    public async Task Other_args_are_not_a_command()
    {
        var code = await RunAsync(Services(), "--urls", "http://localhost:5000");

        Assert.Null(code);
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task Unknown_command_prints_the_usage_and_exits_with_2()
    {
        var code = await RunAsync(Services(), "admin-kit", "nope");

        Assert.Equal(2, code);
        Assert.Contains("Unknown command 'nope'", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Usage:", _error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("pg_read_all_data")]
    public async Task Role_that_is_not_allowed_exits_with_2(string role)
    {
        var code = await RunAsync(Services(), "admin-kit", "migrate", "--grant-to", role);

        Assert.Equal(2, code);
        Assert.Contains($"'{role}'", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_AddAdminKit_exits_with_1()
    {
        var code = await RunAsync(new ServiceCollection().BuildServiceProvider(), "admin-kit", "migrate");

        Assert.Equal(1, code);
        Assert.Contains("AddAdminKit", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Options_that_are_not_valid_exit_with_1()
    {
        var code = await RunAsync(new ServiceCollection().AddAdminKit(_ => { }).Services.BuildServiceProvider(), "admin-kit", "migrate");

        Assert.Equal(1, code);
        Assert.Contains("UsePostgreSql", _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_method_returns_false_for_other_args()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddAdminKit(o => o.UsePostgreSql("Host=localhost"));
        using var host = builder.Build();

        Assert.False(await host.RunAdminKitCommandsAsync(["--urls", "http://localhost:5000"]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => host.RunAdminKitCommandsAsync(null!));
    }

    private static ServiceProvider Services() =>
        new ServiceCollection().AddAdminKit(o => o.UsePostgreSql("Host=localhost")).Services.BuildServiceProvider();

    private Task<int?> RunAsync(IServiceProvider services, params string[] args) =>
        AdminKitCommandRunner.RunAsync(services, args, _output, _error, CancellationToken.None);

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
    }
}
