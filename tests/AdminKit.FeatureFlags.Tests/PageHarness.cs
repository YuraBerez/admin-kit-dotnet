using AdminKit.FeatureFlags;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>An authorization for the page: view, manage, or manage without an MFA session.</summary>
internal sealed class PageAccess(bool manage, bool mfa = true) : IAdminAuthorization
{
    public bool Manage { get; set; } = manage;

    public bool Mfa { get; set; } = mfa;

    /// <summary>Makes the view check fail with an error that is not a denial.</summary>
    public bool ViewFails { get; set; }

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        Task.FromResult(permission == FlagsPermissions.View || (Manage && Mfa));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        if (permission == FlagsPermissions.View)
        {
            return ViewFails ? throw new InvalidOperationException("broken") : Task.CompletedTask;
        }

        if (!Manage)
        {
            throw new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
        }

        return Mfa ? Task.CompletedTask : throw new AdminForbiddenException(permission, AdminForbiddenReason.MfaRequired);
    }
}

/// <summary>The override table in memory: it is the reader and the writer of the service.</summary>
internal sealed class MemoryFlagStore : IFlagRowReader, IFlagWriter
{
    private readonly List<FlagRow> _rows = [];

    public bool Unreadable { get; set; }

    public bool ConflictNext { get; set; }

    public Exception? FailNext { get; set; }

    public TaskCompletionSource? Gate { get; set; }

    public List<FlagWrite> Writes { get; } = [];

    public IReadOnlyList<FlagRow> Rows => _rows;

    public void Add(FlagRow row) => _rows.Add(row);

    public void Clear() => _rows.Clear();

    public async Task<IReadOnlyList<FlagRow>> ReadAsync(CancellationToken cancellationToken)
    {
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        return Unreadable ? throw new InvalidOperationException("down") : [.. _rows];
    }

    public Task<bool> WriteAsync(FlagWrite write, CancellationToken cancellationToken)
    {
        if (FailNext is { } failure)
        {
            FailNext = null;
            throw failure;
        }

        if (ConflictNext)
        {
            ConflictNext = false;
            return Task.FromResult(false);
        }

        Writes.Add(write);
        var old = _rows.FirstOrDefault(r => r.Key == write.StoredKey);
        if (old is not null)
        {
            _rows.Remove(old);
        }

        if (write.Value is not null && write.Declaration is { } declaration)
        {
            _rows.Add(new FlagRow(declaration.Key, write.Kind, FlagValues.StoredName(declaration.Type), write.Value, (old?.Version ?? 0) + 1, "admin-2", DateTimeOffset.UnixEpoch.AddDays(1), write.Schema));
        }

        return Task.FromResult(true);
    }
}

/// <summary>The services of the module over the memory store, with no database.</summary>
internal sealed record FlagParts(FlagsService Flags, DynamicKeysService Dynamic, FlagsConfiguration Configuration, FlagsPoller Poller);

/// <summary>Builds a <see cref="FlagsService"/> and a <see cref="DynamicKeysService"/> over the memory store, with no database.</summary>
internal static class PageHarness
{
    public static FlagsService Service(
        FlagsSettings settings,
        AdminFeatureFlagsBuilder flags,
        MemoryFlagStore store,
        IAdminAuthorization access,
        IDictionary<string, string?>? lower = null) =>
        Parts(settings, flags, store, access, lower).Flags;

    public static FlagParts Parts(
        FlagsSettings settings,
        AdminFeatureFlagsBuilder flags,
        MemoryFlagStore store,
        IAdminAuthorization access,
        IDictionary<string, string?>? lower = null,
        Action<IServiceCollection>? services = null)
    {
        var (root, provider) = TestFlags.Configuration(lower);
        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(root);
        services?.Invoke(collection);
        flags.RegisterServices(collection);
        var container = collection.BuildServiceProvider();
        var time = new FakeTimeProvider();
        var runner = new FlagRuleRunner(settings, container.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<FlagRuleRunner>.Instance);
        var configuration = new FlagsConfiguration(root, provider);
        var poller = TestFlags.Poller(settings, store, provider, root, time);
        var checks = new FlagChecks(settings, configuration, runner, container);
        return new FlagParts(
            new FlagsService(access, settings, store, configuration, runner, checks, store, poller, NullLogger<FlagsService>.Instance),
            new DynamicKeysService(access, settings, store, configuration, checks, store, poller),
            configuration,
            poller);
    }
}
