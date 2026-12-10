using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Helpers that build the flags parts without a database.</summary>
internal static class TestFlags
{
    public static FlagsSettings Settings(Action<AdminFeatureFlagsBuilder> configure, bool readerMode = false)
    {
        var builder = new AdminFeatureFlagsBuilder();
        configure(builder);
        return builder.Build(readerMode);
    }

    public static FlagRow Row(string key, string value, string type = "bool", string kind = "declared", int version = 1, string? schema = null) =>
        new(key, kind, type, value, version, "admin-1", DateTimeOffset.UnixEpoch, schema);

    /// <summary>A configuration root: the lower values, then the flags source, then optional later values.</summary>
    public static (IConfigurationRoot Root, FlagsConfigurationProvider Provider) Configuration(
        IDictionary<string, string?>? lower = null,
        IDictionary<string, string?>? later = null)
    {
        var provider = new FlagsConfigurationProvider();
        var builder = new ConfigurationBuilder()
            .AddInMemoryCollection(lower ?? new Dictionary<string, string?>())
            .Add(new FlagsConfigurationSource(provider));
        if (later is not null)
        {
            builder.AddInMemoryCollection(later);
        }

        return (builder.Build(), provider);
    }

    public static FlagsPoller Poller(
        FlagsSettings settings,
        IFlagRowReader reader,
        FlagsConfigurationProvider provider,
        IConfiguration configuration,
        FakeTimeProvider time) =>
        new(settings, reader, provider, new FlagsConfiguration(configuration, provider), StartCheck(settings, configuration, provider), time, NullLogger<FlagsPoller>.Instance)
        {
            FirstPollOffset = () => TimeSpan.Zero,
        };

    public static FlagsStartCheck StartCheck(FlagsSettings settings, IConfiguration configuration, FlagsConfigurationProvider provider) =>
        new(settings, new FlagsConfiguration(configuration, provider), Options.Create(new AdminKitOptions()), NullLogger<FlagsStartCheck>.Instance);
}

/// <summary>A reader of rows from a delegate.</summary>
internal sealed class FakeReader(Func<CancellationToken, Task<IReadOnlyList<FlagRow>>> read) : IFlagRowReader
{
    public FakeReader(params FlagRow[] rows)
        : this(_ => Task.FromResult<IReadOnlyList<FlagRow>>(rows))
    {
    }

    public int Calls { get; private set; }

    public Task<IReadOnlyList<FlagRow>> ReadAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return read(cancellationToken);
    }
}

/// <summary>An authorization that allows a fixed set of permissions and records the checks.</summary>
internal sealed class TestAuthorization(params string[] allowed) : IAdminAuthorization
{
    public List<string> Checked { get; } = [];

    public Task<bool> HasPermissionAsync(string permission, CancellationToken ct = default) => Task.FromResult(allowed.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken ct = default)
    {
        Checked.Add(permission);
        return allowed.Contains(permission) ? Task.CompletedTask : throw new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
    }
}
