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
            _rows.Add(new FlagRow(declaration.Key, "declared", "bool", write.Value, (old?.Version ?? 0) + 1, "admin-2", DateTimeOffset.UnixEpoch.AddDays(1)));
        }

        return Task.FromResult(true);
    }
}

/// <summary>Builds a <see cref="FlagsService"/> over the memory store, with no database.</summary>
internal static class PageHarness
{
    public static FlagsService Service(
        FlagsSettings settings,
        AdminFeatureFlagsBuilder flags,
        MemoryFlagStore store,
        IAdminAuthorization access,
        IDictionary<string, string?>? lower = null)
    {
        var (root, provider) = TestFlags.Configuration(lower);
        var collection = new ServiceCollection();
        collection.AddSingleton<IConfiguration>(root);
        flags.RegisterServices(collection);
        var container = collection.BuildServiceProvider();
        var time = new FakeTimeProvider();
        var runner = new FlagRuleRunner(settings, container.GetRequiredService<IServiceScopeFactory>(), time, NullLogger<FlagRuleRunner>.Instance);
        return new FlagsService(
            access,
            settings,
            store,
            new FlagsConfiguration(root, provider),
            runner,
            container,
            store,
            TestFlags.Poller(settings, store, provider, root, time),
            NullLogger<FlagsService>.Instance);
    }
}
