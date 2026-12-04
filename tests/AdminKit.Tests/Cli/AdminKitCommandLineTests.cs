using AdminKit.Cli;

namespace AdminKit.Tests.Cli;

public sealed class AdminKitCommandLineTests
{
    [Fact]
    public void Migrate_without_options()
    {
        var result = AdminKitCommandLine.Parse(["migrate"]);

        Assert.Equal(new MigrateCommand(null), result.Command);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Migrate_with_a_role()
    {
        Assert.Equal(new MigrateCommand("Runtime Role"), AdminKitCommandLine.Parse(["migrate", "--grant-to", "Runtime Role"]).Command);
    }

    [Theory]
    [InlineData(new string[0], "No command")]
    [InlineData(new[] { "nope" }, "Unknown command 'nope'")]
    [InlineData(new[] { "migrate", "--grant-to" }, "needs a role name")]
    [InlineData(new[] { "migrate", "--grant-to", "--other" }, "needs a role name")]
    [InlineData(new[] { "migrate", "--grant-to", "a", "--grant-to", "b" }, "more than once")]
    [InlineData(new[] { "migrate", "extra" }, "Unknown argument 'extra'")]
    public void Errors(string[] args, string message)
    {
        var result = AdminKitCommandLine.Parse(args);

        Assert.Null(result.Command);
        Assert.Contains(message, result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "admin-kit" }, true)]
    [InlineData(new[] { "admin-kit", "migrate" }, true)]
    [InlineData(new[] { "--urls", "http://localhost:5000" }, false)]
    [InlineData(new[] { "migrate" }, false)]
    [InlineData(new string[0], false)]
    public void Only_args_that_start_with_admin_kit_are_a_command(string[] args, bool expected)
    {
        Assert.Equal(expected, AdminKitCommandLine.IsAdminKitCommand(args));
    }

    [Fact]
    public void Account_commands()
    {
        Assert.Equal(new CreateSuperAdminCommand("owner@example.com", null), Parse("create-superadmin", "--email", "owner@example.com"));
        Assert.Equal(new CreateSuperAdminCommand("owner@example.com", "Owner Name"), Parse("create-superadmin", "--display-name", "Owner Name", "--email", "owner@example.com"));
        Assert.Equal(new UnlockCommand("owner@example.com"), Parse("unlock", "--email", "owner@example.com"));
        Assert.Equal(new ResetMfaCommand("owner@example.com"), Parse("reset-mfa", "--email", "owner@example.com"));
        Assert.Equal(new ResetPasswordCommand("owner@example.com"), Parse("reset-password", "--email", "owner@example.com"));
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("5m", 5)]
    [InlineData("90m", 90)]
    [InlineData("2h", 120)]
    [InlineData("24h", 1440)]
    public void Setup_token_lifetime(string? expires, int minutes)
    {
        string[] args = expires is null ? ["setup-token"] : ["setup-token", "--expires", expires];

        Assert.Equal(new SetupTokenCommand(TimeSpan.FromMinutes(minutes)), AdminKitCommandLine.Parse(args).Command);
    }

    [Theory]
    [InlineData(new[] { "setup-token", "--expires", "4m" }, "from 5m to 24h")]
    [InlineData(new[] { "setup-token", "--expires", "25h" }, "from 5m to 24h")]
    [InlineData(new[] { "setup-token", "--expires", "30" }, "is not a lifetime")]
    [InlineData(new[] { "setup-token", "--expires", "1d" }, "is not a lifetime")]
    [InlineData(new[] { "setup-token", "--expires", "-5m" }, "is not a lifetime")]
    [InlineData(new[] { "create-superadmin" }, "needs --email")]
    [InlineData(new[] { "create-superadmin", "--email" }, "--email needs a value")]
    [InlineData(new[] { "create-superadmin", "--email", "a@example.com", "--email", "b@example.com" }, "more than once")]
    [InlineData(new[] { "create-superadmin", "--email", "a@example.com", "--role", "x" }, "Unknown argument '--role'")]
    [InlineData(new[] { "unlock", "--display-name", "x" }, "Unknown argument '--display-name'")]
    [InlineData(new[] { "reset-mfa" }, "needs --email")]
    [InlineData(new[] { "reset-password" }, "needs --email")]
    public void Account_command_errors(string[] args, string message)
    {
        var result = AdminKitCommandLine.Parse(args);

        Assert.Null(result.Command);
        Assert.Contains(message, result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("create-superadmin", "--email", "a@example.com", "--password", "secret-value")]
    [InlineData("create-superadmin", "--password=secret-value", "--email", "a@example.com")]
    [InlineData("reset-password", "--email", "a@example.com", "--Password", "secret-value")]
    [InlineData("migrate", "--password", "secret-value")]
    public void A_password_argument_is_refused_and_not_echoed(params string[] args)
    {
        var result = AdminKitCommandLine.Parse(args);

        Assert.Null(result.Command);
        Assert.Contains("never accepted as an argument", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", result.Error, StringComparison.Ordinal);
    }

    private static AdminKitCommand? Parse(params string[] args) => AdminKitCommandLine.Parse(args).Command;
}
