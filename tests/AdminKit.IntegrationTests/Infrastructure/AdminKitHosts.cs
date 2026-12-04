using AdminKit.Cli;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>A generic host with AdminKit, not started: what a command sees.</summary>
internal static class AdminKitHosts
{
    public static IHost Build(Action<AdminKitOptions> configure, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddAdminKit(configure);
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    public static async Task<CommandResult> RunAsync(Action<AdminKitOptions> configure, params string[] args)
    {
        using var host = Build(configure);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await AdminKitCommandRunner.RunAsync(host.Services, args, output, error, CancellationToken.None);
        return new CommandResult(code, output.ToString(), error.ToString());
    }
}

internal sealed record CommandResult(int? ExitCode, string Output, string Error);
