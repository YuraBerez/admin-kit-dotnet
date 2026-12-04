using AdminKit.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Hosting;

/// <summary>How the Data Protection key ring is stored, as far as AdminKit can see.</summary>
internal enum KeyPersistence
{
    /// <summary><c>KeyManagementOptions.XmlRepository</c> is set (<c>PersistKeysTo...</c> or an own repository).</summary>
    Persisted = 0,

    /// <summary>
    /// Azure App Service with app storage: the default repository is the shared <c>%HOME%</c> key
    /// directory. On Windows app storage is on unless <c>WEBSITES_ENABLE_APP_SERVICE_STORAGE</c> is
    /// <c>false</c>. On Linux only an explicit <c>true</c> counts: a custom container has it off by
    /// default, and the check cannot tell a custom container from a built-in image.
    /// </summary>
    AppServiceStorage = 1,

    /// <summary>No repository set (chosen at run time, can be in memory or in a container layer), or the ephemeral provider.</summary>
    NotPersisted = 2,
}

/// <summary>
/// Start check: TOTP secrets and admin cookies need a key ring that survives a restart. Outside
/// Development a key ring that is not persisted stops the start, unless
/// <see cref="AdminKitOptions.AllowUnpersistedDataProtectionKeys"/> is set.
/// </summary>
internal sealed partial class AdminKitKeyPersistenceCheck(
    IOptions<AdminKitOptions> options,
    IOptions<KeyManagementOptions> keyManagement,
    IDataProtectionProvider provider,
    IConfiguration configuration,
    IHostEnvironment environment,
    ILogger<AdminKitKeyPersistenceCheck> logger) : IHostedLifecycleService
{
    internal const string NotPersistedMessage =
        "Data Protection keys are not persisted. TOTP secrets and admin cookies will not survive a restart. Call PersistKeysTo... or StoreDataProtectionKeysInAdminSchema(), or set AllowUnpersistedDataProtectionKeys. On Azure App Service for Linux, WEBSITES_ENABLE_APP_SERVICE_STORAGE=true also persists them.";

    public static KeyPersistence Classify(KeyManagementOptions keyManagement, IDataProtectionProvider provider, IConfiguration configuration, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(keyManagement);
        ArgumentNullException.ThrowIfNull(configuration);
        if (provider is EphemeralDataProtectionProvider)
        {
            return KeyPersistence.NotPersisted;
        }

        if (keyManagement.XmlRepository is not null)
        {
            return KeyPersistence.Persisted;
        }

        if (string.IsNullOrEmpty(configuration["WEBSITE_INSTANCE_ID"]))
        {
            return KeyPersistence.NotPersisted;
        }

        var storage = configuration["WEBSITES_ENABLE_APP_SERVICE_STORAGE"];
        var enabled = isWindows
            ? !string.Equals(storage, "false", StringComparison.OrdinalIgnoreCase)
            : string.Equals(storage, "true", StringComparison.OrdinalIgnoreCase);
        return enabled ? KeyPersistence.AppServiceStorage : KeyPersistence.NotPersisted;
    }

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        switch (Classify(keyManagement.Value, provider, configuration, OperatingSystem.IsWindows()))
        {
            case KeyPersistence.AppServiceStorage:
                LogAppServiceStorage(logger);
                break;
            case KeyPersistence.NotPersisted when environment.IsDevelopment() || options.Value.AllowUnpersistedDataProtectionKeys:
                LogNotPersisted(logger);
                break;
            case KeyPersistence.NotPersisted:
                throw new OptionsValidationException(Options.DefaultName, typeof(AdminKitOptions), [NotPersistedMessage]);
        }

        if (keyManagement.Value.XmlRepository is AdminKitXmlRepository && keyManagement.Value.XmlEncryptor is null)
        {
            LogKeysNotEncrypted(logger);
        }

        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = NotPersistedMessage)]
    private static partial void LogNotPersisted(ILogger logger);

    [LoggerMessage(EventId = 24, Level = LogLevel.Warning, Message = "AdminKit: Data Protection keys are stored in schema admin without encryption at rest. A copy of the database then holds the keys and the data they protect. Call ProtectKeysWithCertificate, a key management service or another ProtectKeysWith... method.")]
    private static partial void LogKeysNotEncrypted(ILogger logger);

    [LoggerMessage(EventId = 21, Level = LogLevel.Information, Message = "AdminKit: the Data Protection keys use the Azure App Service key directory, which App Service shares between instances.")]
    private static partial void LogAppServiceStorage(ILogger logger);
}
