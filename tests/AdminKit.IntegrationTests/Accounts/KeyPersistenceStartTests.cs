using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests.Accounts;

public sealed class KeyPersistenceStartTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Host_outside_Development_without_persisted_keys_does_not_start()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync(), ("AdminKit:AllowUnpersistedDataProtectionKeys", "false"));

        var ex = Assert.Throws<OptionsValidationException>(() => factory.CreateClient().Dispose());

        Assert.Contains("PersistKeysTo", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_opt_out_turns_the_error_into_a_warning()
    {
        await using var factory = Factory(await postgres.CreateDatabaseAsync(), ("AdminKit:AllowUnpersistedDataProtectionKeys", "true"));

        factory.CreateClient().Dispose();

        Assert.Contains(factory.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("not persisted", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(null, null)]
    public async Task Azure_App_Service_storage_is_accepted(string? enableStorage, bool? startsOrOnWindowsOnly)
    {
        // Unset: app storage on Windows; off by default on a Linux custom container, so refused there.
        var starts = startsOrOnWindowsOnly ?? OperatingSystem.IsWindows();
        await using var factory = Factory(
            await postgres.CreateDatabaseAsync(),
            ("AdminKit:AllowUnpersistedDataProtectionKeys", "false"),
            ("WEBSITE_INSTANCE_ID", "abc123"),
            ("WEBSITES_ENABLE_APP_SERVICE_STORAGE", enableStorage));

        if (starts)
        {
            factory.CreateClient().Dispose();
            Assert.Contains(factory.Log.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("App Service", StringComparison.Ordinal));
        }
        else
        {
            Assert.Throws<OptionsValidationException>(() => factory.CreateClient().Dispose());
        }
    }

    private static TestHostFactory Factory(string db, params (string Key, string? Value)[] settings)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:AdminKit"] = db, ["AdminKit:ApplyMigrationsOnStart"] = "true", ["PersistKeys"] = "false" };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        return new TestHostFactory(values);
    }
}
