using AdminKit.Cli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>A generic host with AdminKit, not started: what a command sees.</summary>
internal static class AdminKitHosts
{
    public const string TotpIssuer = "AdminKit Test";

    /// <summary>
    /// Builds the host. The options get a test <see cref="AdminKitOptions.TotpIssuer"/> first;
    /// <paramref name="modules"/> registers modules; <paramref name="services"/> runs after both, so it
    /// can replace services.
    /// </summary>
    public static IHost Build(
        Action<AdminKitOptions> configure,
        Action<IServiceCollection>? services = null,
        Action<AdminKitBuilder>? modules = null,
        string? applicationName = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = applicationName });
        builder.Services.AddLogging();
        var adminKit = builder.Services.AddAdminKit(o =>
        {
            o.TotpIssuer = TotpIssuer;
            configure(o);
        });
        modules?.Invoke(adminKit);
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    public static async Task<CommandResult> RunAsync(Action<AdminKitOptions> configure, params string[] args)
    {
        using var host = Build(configure);
        return await RunAsync(host, TestInput.None, args);
    }

    /// <summary>Runs a command on a built host with the given input.</summary>
    public static async Task<CommandResult> RunAsync(IHost host, CliInput input, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await AdminKitCommandRunner.RunAsync(host.Services, args, output, error, CancellationToken.None, input);
        return new CommandResult(code, output.ToString(), error.ToString());
    }
}

internal sealed record CommandResult(int? ExitCode, string Output, string Error);
