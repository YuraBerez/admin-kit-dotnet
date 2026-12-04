using AdminKit.Cli;

namespace Microsoft.Extensions.Hosting;

/// <summary>Runs AdminKit commands from the host's own executable.</summary>
public static class AdminKitHostExtensions
{
    /// <summary>
    /// When <paramref name="args"/> start with <c>admin-kit</c>, runs that command, sets
    /// <see cref="Environment.ExitCode"/> (0 success, 1 failure, 2 unknown command or bad
    /// arguments) and returns true; the host must then exit without <c>Run</c>. Returns false for
    /// other arguments. Call it after <c>Build()</c>:
    /// <c>if (await app.RunAdminKitCommandsAsync(args)) return;</c>
    /// </summary>
    /// <param name="host">The built host. It is not started.</param>
    /// <param name="args">The command-line arguments of the host.</param>
    /// <returns>True when the arguments were an AdminKit command.</returns>
    public static async Task<bool> RunAdminKitCommandsAsync(this IHost host, string[] args)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(args);

        var exitCode = await AdminKitCommandRunner.RunAsync(host.Services, args, Console.Out, Console.Error, CancellationToken.None)
            .ConfigureAwait(false);
        if (exitCode is null)
        {
            return false;
        }

        Environment.ExitCode = exitCode.Value;
        return true;
    }
}
