using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Tests;

/// <summary>Records every definition of a module.</summary>
internal sealed class RecordingModuleBuilder(string moduleId) : IAdminModuleBuilder
{
    public string ModuleId => moduleId;

    public IServiceCollection Services { get; } = new ServiceCollection();

    public Type? Strings { get; private set; }

    public List<(string Name, string Description, AdminBuiltInRoles GrantTo, bool Sensitive)> Permissions { get; } = [];

    public List<Assembly> Pages { get; } = [];

    public List<(string Id, string Title, string? Icon, int Order)> Groups { get; } = [];

    public List<(Type Page, string Title, string? Group, int Order)> MenuItems { get; } = [];

    public List<(Type Component, string Title, string Permission, string? UserType)> UserTabs { get; } = [];

    public List<(Type Component, string Key, string Title, string Permission, int Order, AdminWidgetWidth Width)> Widgets { get; } = [];

    public int Others { get; private set; }

    public IAdminModuleBuilder UseStrings<TResources>()
    {
        Strings = typeof(TResources);
        return this;
    }

    public IAdminModuleBuilder AddPermission(string name, string description, AdminBuiltInRoles grantTo, bool sensitive = false)
    {
        Permissions.Add((name, description, grantTo, sensitive));
        return this;
    }

    public IAdminModuleBuilder AddPages(Assembly assembly)
    {
        Pages.Add(assembly);
        return this;
    }

    public IAdminModuleBuilder AddMenuGroup(string id, string title, string? icon = null, int order = 0)
    {
        Groups.Add((id, title, icon, order));
        return this;
    }

    public IAdminModuleBuilder AddMenuItem<TPage>(string title, string? group = null, string? icon = null, int order = 0)
        where TPage : IComponent
    {
        MenuItems.Add((typeof(TPage), title, group, order));
        return this;
    }

    public IAdminModuleBuilder AddUserTab<TComponent>(string title, string permission, string? userType = null, int order = 0)
        where TComponent : IComponent
    {
        UserTabs.Add((typeof(TComponent), title, permission, userType));
        return this;
    }

    public IAdminModuleBuilder AddDashboardWidget<TComponent>(string title, string permission, int order = 0)
        where TComponent : IComponent
    {
        Others++;
        return this;
    }

    public IAdminModuleBuilder AddKeyedDashboardWidget<TComponent>(string key, string title, string permission, int order = 0, AdminWidgetWidth width = AdminWidgetWidth.TwoThirds)
        where TComponent : IComponent
    {
        Widgets.Add((typeof(TComponent), key, title, permission, order, width));
        return this;
    }

    public IAdminModuleBuilder AddAction<TTarget>(AdminActionDefinition<TTarget> action)
        where TTarget : notnull
    {
        Others++;
        return this;
    }
}

/// <summary>An authorization that grants the permissions of a set; the others throw <see cref="AdminForbiddenException"/>.</summary>
internal sealed class FakeAuthorization(params string[] granted) : IAdminAuthorization
{
    public HashSet<string> Granted { get; } = [.. granted];

    public List<string> Checks { get; } = [];

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        Task.FromResult(Granted.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        Checks.Add(permission);
        return Granted.Contains(permission)
            ? Task.CompletedTask
            : Task.FromException(new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission));
    }
}

/// <summary>
/// A catalog provider for the tests. Registered scoped: every instance gets a number, and the
/// test sees which instances were created and disposed.
/// </summary>
internal sealed class FakeCatalogProvider(FakeCatalogSource source) : IEntitlementCatalogProvider, IDisposable
{
    public int Number { get; } = source.NextNumber();

    public ValueTask<EntitlementCatalog> GetCatalogAsync(CancellationToken ct = default)
    {
        source.Calls.Add(Number);
        return new ValueTask<EntitlementCatalog>(source.Read(ct));
    }

    private bool _disposed;

    // Registered as itself and as the interface: the container disposes it once per registration.
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            source.Disposed.Add(Number);
        }
    }
}

/// <summary>The shared state of the <see cref="FakeCatalogProvider"/> instances of one test.</summary>
internal sealed class FakeCatalogSource
{
    private int _next;

    public List<int> Calls { get; } = [];

    public List<int> Disposed { get; } = [];

    /// <summary>The result of a read; by default <see cref="BillingTestKit.Catalog"/>.</summary>
    public Func<CancellationToken, Task<EntitlementCatalog>> Read { get; set; } = _ => Task.FromResult(BillingTestKit.Catalog());

    public int NextNumber() => Interlocked.Increment(ref _next);
}

/// <summary>The context of a signed-in admin with an MFA session.</summary>
internal sealed class FakeAdminContext(string adminId = "a-1") : IAdminContext
{
    public AdminActor Actor { get; } = new(adminId, "Admin One", AdminActorKind.Admin);

    public bool IsMfaSession => true;

    public System.Net.IPAddress? RemoteIp => null;

    public string CorrelationId => "test";
}

/// <summary>A unit of work that runs the work.</summary>
internal sealed class FakeUnitOfWork : IAdminUnitOfWork
{
    public int Runs { get; private set; }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        Runs++;
        return work(cancellationToken);
    }
}

/// <summary>An audit log that keeps the entries of <c>WriteAroundAsync</c>: the attempted entry, then the result.</summary>
internal sealed class FakeAuditLog : IAdminAuditLog
{
    public List<(AdminAuditEntry Entry, AdminAuditOutcome Outcome, string? Reason, object? After)> Entries { get; } = [];

    /// <summary>Runs after the attempted entry and before the operation (for example a slow audit write).</summary>
    public Action? BeforeOperation { get; set; }

    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The billing module writes only around a call.");

    public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        WriteAroundAsync(entry, operation, _ => AdminAuditResult.Succeeded(entry.After), cancellationToken);

    public async Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken = default)
    {
        Entries.Add((entry, AdminAuditOutcome.Attempted, entry.Reason, entry.After));
        BeforeOperation?.Invoke();
        T value;
        try
        {
            value = await operation(cancellationToken);
        }
        catch (Exception ex)
        {
            Entries.Add((entry, AdminAuditOutcome.Failed, ex.GetType().Name, null));
            throw;
        }

        var mapped = result(value);
        Entries.Add((entry, mapped.Outcome, mapped.Reason ?? entry.Reason, mapped.After));
        return value;
    }
}

/// <summary>A logger that keeps the entries.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, EventId Id, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, eventId, formatter(state, exception), exception));
}

internal static class BillingTestKit
{
    /// <summary>A small catalog: two features, two entitlements, three products (one with a plan and an offer, one Stripe).</summary>
    public static EntitlementCatalog Catalog() => EntitlementCatalog.Create(
        [new FeatureDefinition("no_ads") { DisplayName = "No ads" }, new FeatureDefinition("offline_maps")],
        [
            new EntitlementDefinition("premium") { DisplayName = "Premium", FeatureKeys = ["no_ads", "offline_maps"] },
            new EntitlementDefinition("basic") { FeatureKeys = ["no_ads"] },
        ],
        [
            new ProductMapping(new ProductRef { Store = Store.AppStore, ProductId = "com.example.premium.monthly" }) { DisplayName = "Premium monthly", EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "yearly", OfferId = "trial" }) { EntitlementKeys = ["premium"] },
            new ProductMapping(new ProductRef { Store = Store.Stripe, ProductId = "prod_basic", PlanId = "price_basic_monthly" }) { EntitlementKeys = ["basic"] },
        ],
        version: "v-7");

    /// <summary>The settings of a module with the given timeout and one mapped user type.</summary>
    public static BillingSettings Settings(TimeSpan? timeout = null)
    {
        var options = new AdminStoreBillingOptions().MapUserType("customer");
        if (timeout is { } value)
        {
            options.OperationTimeout = value;
        }

        return options.Build();
    }
}
