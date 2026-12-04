using AdminKit.Hosting;

namespace AdminKit.Tests.Hosting;

public sealed class AdminKitOptionsValidatorTests
{
    private const string Valid = "Host=localhost;Database=app;Username=app";
    private readonly AdminKitOptionsValidator _validator = new();

    [Fact]
    public void Valid_options_pass()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = "runtime", ApplyMigrationsOnStart = true }.UseNpgsql(Valid);

        Assert.True(_validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void UseNpgsql_not_called_fails_with_the_fix()
    {
        var result = _validator.Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        Assert.Contains("UseNpgsql", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a connection string")]
    [InlineData("Host=localhost;NoSuchKeyword=1")]
    public void Connection_string_that_does_not_parse_fails(string connectionString)
    {
        var result = _validator.Validate(null, new AdminKitOptions().UseNpgsql(connectionString));

        Assert.True(result.Failed);
        Assert.Contains("UseNpgsql", result.FailureMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(connectionString, result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrations_connection_string_that_does_not_parse_fails()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = "nonsense" }.UseNpgsql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsConnectionString), result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public")]
    [InlineData("PUBLIC")]
    [InlineData("pg_read_all_data")]
    [InlineData("")]
    public void MigrationsGrantTo_rejects_names_that_are_not_allowed(string role)
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsConnectionString = Valid, MigrationsGrantTo = role }.UseNpgsql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsGrantTo), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_needs_a_migrations_connection_string()
    {
        var result = _validator.Validate(null, new AdminKitOptions { MigrationsGrantTo = "runtime" }.UseNpgsql(Valid));

        Assert.True(result.Failed);
        Assert.Contains(nameof(AdminKitOptions.MigrationsConnectionString), result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void MigrationsGrantTo_cannot_be_the_migration_user()
    {
        var options = new AdminKitOptions { MigrationsConnectionString = "Host=localhost;Username=owner", MigrationsGrantTo = "owner" }.UseNpgsql(Valid);

        var result = _validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("user of MigrationsConnectionString", result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void UseNpgsql_needs_a_value(string? connectionString)
    {
        Assert.ThrowsAny<ArgumentException>(() => new AdminKitOptions().UseNpgsql(connectionString!));
    }
}
