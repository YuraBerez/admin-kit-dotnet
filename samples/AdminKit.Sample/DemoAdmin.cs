namespace AdminKit.Sample;

/// <summary>
/// Creates a demo SuperAdmin on a new demo database, so that <c>dotnet run</c> needs no setup token.
/// The password is public and for local use only: the sample sets it in <c>appsettings.Development.json</c>,
/// and the code never runs outside Development. A real host uses the setup token
/// (<c>admin-kit setup-token</c>) and keeps no password in a file.
/// </summary>
internal static class DemoAdmin
{
    public static async Task CreateAsync(WebApplication app, string email, string password)
    {
        // The command line reads the password from this variable, never from an argument.
        Environment.SetEnvironmentVariable("ADMINKIT_SUPERADMIN_PASSWORD", password);
        try
        {
            // The admin tables must exist before the account.
            await app.RunAdminKitCommandsAsync(["admin-kit", "migrate"]);
            await app.RunAdminKitCommandsAsync(["admin-kit", "create-superadmin", "--email", email, "--display-name", "Demo Admin"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ADMINKIT_SUPERADMIN_PASSWORD", null);

            // RunAdminKitCommandsAsync sets the exit code of the process; this start is not a command run.
            Environment.ExitCode = 0;
        }
    }
}
