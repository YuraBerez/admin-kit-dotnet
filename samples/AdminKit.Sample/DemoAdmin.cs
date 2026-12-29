namespace AdminKit.Sample;

/// <summary>
/// Creates a demo SuperAdmin on a new demo database, so that <c>dotnet run</c> needs no setup token.
/// The password is public and for local use only: the sample sets it in <c>appsettings.Development.json</c>.
/// The caller checks that the environment is Development (see Program.cs). A real host uses the setup token
/// (<c>admin-kit setup-token</c>) and keeps no password in a file.
/// </summary>
internal static class DemoAdmin
{
    private const string PasswordVariable = "ADMINKIT_SUPERADMIN_PASSWORD";

    /// <exception cref="InvalidOperationException">An AdminKit command failed. The host does not start.</exception>
    public static async Task CreateAsync(WebApplication app, string email, string password)
    {
        // The command line reads the password from this variable, never from an argument.
        Environment.SetEnvironmentVariable(PasswordVariable, password);
        var exitCodeBeforeStart = Environment.ExitCode;
        try
        {
            // The admin tables must exist before the account.
            await RunCommandAsync(app, ["admin-kit", "migrate"]);
            await RunCommandAsync(app, ["admin-kit", "create-superadmin", "--email", email, "--display-name", "Demo Admin"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PasswordVariable, null);
        }

        // RunAdminKitCommandsAsync sets the exit code of the process. This start is not a command run,
        // so the code that was set before it is restored. A failed command throws above and keeps its code.
        Environment.ExitCode = exitCodeBeforeStart;
    }

    private static async Task RunCommandAsync(WebApplication app, string[] args)
    {
        await app.RunAdminKitCommandsAsync(args);

        var exitCode = Environment.ExitCode;
        if (exitCode != 0)
        {
            // The command has printed its reason to the console. The customers are already saved, so the next
            // start does not create the admin again: a fresh demo database is the only way to retry.
            throw new InvalidOperationException(
                $"The demo SuperAdmin could not be created: 'admin-kit {args[1]}' failed with exit code {exitCode} (the reason is printed above). " +
                "Run 'docker compose down -v' to remove the demo database, then start the demo host again.");
        }
    }
}
