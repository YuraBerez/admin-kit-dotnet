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
}
