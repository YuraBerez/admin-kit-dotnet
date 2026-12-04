using AdminKit.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Hosting;

public sealed class AdminKitKeyPersistenceCheckTests
{
    private static readonly IDataProtectionProvider KeyRingProvider = DataProtectionProvider.Create("AdminKit.Tests");

    [Fact]
    public void A_repository_counts_as_persisted()
    {
        var keyManagement = new KeyManagementOptions { XmlRepository = new NoKeysRepository() };

        Assert.Equal(KeyPersistence.Persisted, AdminKitKeyPersistenceCheck.Classify(keyManagement, KeyRingProvider, Config(), isWindows: false));
    }

    [Fact]
    public void No_repository_is_not_persisted()
    {
        Assert.Equal(KeyPersistence.NotPersisted, AdminKitKeyPersistenceCheck.Classify(new KeyManagementOptions(), KeyRingProvider, Config(), isWindows: false));
    }

    [Fact]
    public void The_ephemeral_provider_is_not_persisted_even_with_a_repository()
    {
        var keyManagement = new KeyManagementOptions { XmlRepository = new NoKeysRepository() };

        Assert.Equal(KeyPersistence.NotPersisted, AdminKitKeyPersistenceCheck.Classify(keyManagement, new EphemeralDataProtectionProvider(), Config(), isWindows: true));
    }

    [Theory]
    [InlineData(true, null, nameof(KeyPersistence.AppServiceStorage))]
    [InlineData(true, "true", nameof(KeyPersistence.AppServiceStorage))]
    [InlineData(true, "false", nameof(KeyPersistence.NotPersisted))]
    [InlineData(true, "FALSE", nameof(KeyPersistence.NotPersisted))]
    [InlineData(false, null, nameof(KeyPersistence.NotPersisted))]
    [InlineData(false, "", nameof(KeyPersistence.NotPersisted))]
    [InlineData(false, "true", nameof(KeyPersistence.AppServiceStorage))]
    [InlineData(false, "TRUE", nameof(KeyPersistence.AppServiceStorage))]
    [InlineData(false, "false", nameof(KeyPersistence.NotPersisted))]
    public void Azure_App_Service_storage_is_detected(bool isWindows, string? enableStorage, string expectedName)
    {
        var expected = Enum.Parse<KeyPersistence>(expectedName);
        var configuration = Config(("WEBSITE_INSTANCE_ID", "abc123"), ("WEBSITES_ENABLE_APP_SERVICE_STORAGE", enableStorage));

        Assert.Equal(expected, AdminKitKeyPersistenceCheck.Classify(new KeyManagementOptions(), KeyRingProvider, configuration, isWindows));
    }

    [Theory]
    [InlineData("Production", false, true, LogLevel.None)]
    [InlineData("Production", true, false, LogLevel.Warning)]
    [InlineData("Staging", false, true, LogLevel.None)]
    [InlineData("Development", false, false, LogLevel.Warning)]
    [InlineData("Development", true, false, LogLevel.Warning)]
    public async Task Not_persisted_fails_outside_Development_unless_allowed(string environment, bool allow, bool fails, LogLevel logged)
    {
        var logger = new ListLogger();
        var check = Check(new KeyManagementOptions(), environment, allow, Config(), logger);

        if (fails)
        {
            var ex = await Assert.ThrowsAsync<OptionsValidationException>(() => check.StartingAsync(CancellationToken.None));
            Assert.Contains("AllowUnpersistedDataProtectionKeys", ex.Message, StringComparison.Ordinal);
        }
        else
        {
            await check.StartingAsync(CancellationToken.None);
        }

        Assert.Equal(logged, logger.Levels.DefaultIfEmpty(LogLevel.None).Single());
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task Persisted_keys_log_nothing(string environment)
    {
        var logger = new ListLogger();
        var keyManagement = new KeyManagementOptions { XmlRepository = new NoKeysRepository() };

        await Check(keyManagement, environment, false, Config(), logger).StartingAsync(CancellationToken.None);

        Assert.Empty(logger.Levels);
    }

    [Fact]
    public async Task App_Service_storage_logs_information_in_Production()
    {
        var logger = new ListLogger();

        var configuration = Config(("WEBSITE_INSTANCE_ID", "abc123"), ("WEBSITES_ENABLE_APP_SERVICE_STORAGE", "true"));

        await Check(new KeyManagementOptions(), "Production", false, configuration, logger).StartingAsync(CancellationToken.None);

        Assert.Equal([LogLevel.Information], logger.Levels);
    }

    private static AdminKitKeyPersistenceCheck Check(KeyManagementOptions keyManagement, string environment, bool allow, IConfiguration configuration, ListLogger logger) =>
        new(
            Options.Create(new AdminKitOptions { AllowUnpersistedDataProtectionKeys = allow }),
            Options.Create(keyManagement),
            KeyRingProvider,
            configuration,
            new TestEnvironment(environment),
            logger);

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, v.Value))).Build();

    private sealed class NoKeysRepository : IXmlRepository
    {
        public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements() => [];

        public void StoreElement(System.Xml.Linq.XElement element, string friendlyName)
        {
        }
    }

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class ListLogger : ILogger<AdminKitKeyPersistenceCheck>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
