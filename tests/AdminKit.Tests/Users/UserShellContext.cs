using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.TestModule;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using AdminKit.Tests.Shell;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

/// <summary>A user service that returns a set list and records the queries.</summary>
internal sealed class FakeUserService : IAdminUserService
{
    public List<(string Type, AdminUserQuery Query)> Searches { get; } = [];

    public Func<AdminUserType, AdminUserQuery, AdminUserList> List { get; set; } = (_, _) => new AdminUserList { Items = [], TotalCount = 0 };

    /// <summary>When set, a search waits for it (a slow store); it gets the cancellation token and does not honor it.</summary>
    public Func<AdminUserQuery, Task<AdminUserList>>? ListAsync { get; set; }

    public Exception? Throw { get; set; }

    public Task<AdminUserList> SearchAsync(AdminUserType type, AdminUserQuery query, CancellationToken cancellationToken = default)
    {
        Searches.Add((type.Key, query));
        if (ListAsync is { } slow)
        {
            return slow(query);
        }

        return Throw is { } exception ? Task.FromException<AdminUserList>(exception) : Task.FromResult(List(type, query));
    }

    public List<(string Type, string UserId)> Finds { get; } = [];

    /// <summary>The user that a find returns, by ID (null: not found).</summary>
    public Func<AdminUserType, string, AdminUserDetails?> Find { get; set; } = (_, _) => null;

    public Exception? FindThrows { get; set; }

    public List<(AdminUserDetails User, IReadOnlyDictionary<string, object?> Changes, string? Reason)> ProfileChanges { get; } = [];

    public List<(AdminUserDetails User, string NewEmail, string Reason)> EmailChanges { get; } = [];

    /// <summary>The result of a write.</summary>
    public AdminUserResult WriteResult { get; set; } = AdminUserResult.Success();

    /// <summary>Thrown by a write when set.</summary>
    public Exception? WriteThrows { get; set; }

    public Task<AdminUserDetails?> FindAsync(AdminUserType type, string userId, CancellationToken cancellationToken = default)
    {
        Finds.Add((type.Key, userId));
        return FindThrows is { } exception ? Task.FromException<AdminUserDetails?>(exception) : Task.FromResult(Find(type, userId));
    }

    public Task<AdminUserResult> UpdateProfileAsync(AdminUserType type, AdminUserDetails loaded, IReadOnlyDictionary<string, object?> changes, string? reason, CancellationToken cancellationToken = default)
    {
        ProfileChanges.Add((loaded, changes, reason));
        return WriteThrows is { } exception ? Task.FromException<AdminUserResult>(exception) : Task.FromResult(WriteResult);
    }

    public Task<AdminUserResult> RequestEmailChangeAsync(AdminUserType type, AdminUserDetails loaded, string newEmail, string reason, CancellationToken cancellationToken = default)
    {
        EmailChanges.Add((loaded, newEmail, reason));
        return WriteThrows is { } exception ? Task.FromException<AdminUserResult>(exception) : Task.FromResult(WriteResult);
    }

    /// <summary>The action writes: (type, user ID, operation, reason).</summary>
    public List<(string Type, string UserId, string Operation, string Reason)> ActionWrites { get; } = [];

    public Task<AdminUserResult> SetBlockedAsync(AdminUserType type, string userId, bool blocked, string reason, CancellationToken cancellationToken = default)
    {
        ActionWrites.Add((type.Key, userId, blocked ? "block" : "unblock", reason));
        return WriteThrows is { } exception ? Task.FromException<AdminUserResult>(exception) : Task.FromResult(WriteResult);
    }

    /// <summary>The stats store that <see cref="ReadStatsAsync{T}"/> reads, by user type key.</summary>
    public Dictionary<string, IAdminUserStatsStore> Stats { get; } = [];

    public List<string> StatsReads { get; } = [];

    public Task<T> ReadStatsAsync<T>(AdminUserType type, string operation, Func<IAdminUserStatsStore, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        StatsReads.Add($"{type.Key}:{operation}");
        return read(Stats[type.Key], cancellationToken);
    }

    public Task<AdminUserResult> SendPasswordResetAsync(AdminUserType type, string userId, string reason, CancellationToken cancellationToken = default)
    {
        ActionWrites.Add((type.Key, userId, "reset_password", reason));
        return WriteThrows is { } exception ? Task.FromException<AdminUserResult>(exception) : Task.FromResult(WriteResult);
    }
}

/// <summary>The shell context with the user types <c>customer</c> (fields) and <c>partner</c>, their read permissions and a fake user service.</summary>
public abstract class UserShellContext : ShellTestContext
{
    protected UserShellContext()
    {
        var options = new AdminUserTypeOptions { DisplayName = "Customers" };
        foreach (var field in FakeUserTypes.CustomerFields)
        {
            options.Fields.Add(field);
        }

        Catalog = AdminUserTypeCatalog.Build(
        [
            AdminUserType.Create("customer", typeof(FakeUserStore), options),
            AdminUserType.Create("partner", typeof(ReadOnlyUserStore), new AdminUserTypeOptions { DisplayName = "Partners" }),
        ]);
        Services.AddSingleton(Catalog);
        Services.AddSingleton(Registry());
        Services.AddSingleton<IAdminUserService>(UserService);
        Services.AddSingleton<AdminUserValues>();

        // The action bars: the real runner with the real unit on the fake database and an in-memory audit.
        Services.AddSingleton<IAdminUnitOfWork>(sp => sp.GetRequiredService<AdminKit.Data.AdminUnitOfWork>());
        Services.AddSingleton<IAdminAuditLog>(Audit);
        Services.AddScoped<AdminActionRunner>();
    }

    internal FakeAuditLog Audit { get; } = new();

    /// <summary>Uses a module catalog with the built-in actions of the user types (customer: block, unblock, reset password; partner: none).</summary>
    internal AdminModuleCatalog UseUserActions()
    {
        var registered = new ServiceCollection();
        var set = new AdminModuleSet(registered);
        foreach (var module in AdminBuiltInModules.Create())
        {
            set.Add(module, isBuiltIn: true);
        }

        foreach (var type in Catalog.Types)
        {
            set.AddUserType(type);
        }

        var catalog = AdminModuleCatalog.Build(set.Freeze(), null);
        Assert.Empty(catalog.Errors);
        Services.AddSingleton(catalog);
        // The availability checks of the user widgets, as the real registration adds them.
        foreach (var check in registered.Where(d => d.ImplementationInstance is AdminUserStatsAvailability))
        {
            Services.Add(check);
        }

        return catalog;
    }

    internal AdminUserTypeCatalog Catalog { get; }

    internal FakeUserService UserService { get; } = new();

    internal static AdminPermissionRegistry Registry() => AdminPermissionRegistry.Build(
        [
            .. AdminBuiltInModules.Permissions,
            .. EvaluatorKit.TestPermissions,
            new("users.customer.read", "users", "PermissionUsersRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
            new("users.customer.edit", "users", "PermissionUsersEdit", AdminBuiltInRoles.Admin),
            new("users.customer.change_email", "users", "PermissionUsersChangeEmail", AdminBuiltInRoles.Admin, Sensitive: true),
            new("users.customer.block", "users", "PermissionUsersBlock", AdminBuiltInRoles.Admin, Sensitive: true),
            new("users.customer.reset_password", "users", "PermissionUsersResetPassword", AdminBuiltInRoles.Admin, Sensitive: true),
            new("users.partner.read", "users", "PermissionUsersRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
        ],
        [],
        ["customer", "partner"]);
}
