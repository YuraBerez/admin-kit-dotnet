using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.TestModule;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Shell;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Users;

/// <summary>A user service that returns a set list and records the queries.</summary>
internal sealed class FakeUserService : IAdminUserService
{
    public List<(string Type, AdminUserQuery Query)> Searches { get; } = [];

    public Func<AdminUserType, AdminUserQuery, AdminUserList> List { get; set; } = (_, _) => new AdminUserList { Items = [], TotalCount = 0 };

    public Exception? Throw { get; set; }

    public Task<AdminUserList> SearchAsync(AdminUserType type, AdminUserQuery query, CancellationToken cancellationToken = default)
    {
        Searches.Add((type.Key, query));
        return Throw is { } exception ? Task.FromException<AdminUserList>(exception) : Task.FromResult(List(type, query));
    }

    public Task<AdminUserDetails?> FindAsync(AdminUserType type, string userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<AdminUserDetails?>(null);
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
    }

    internal AdminUserTypeCatalog Catalog { get; }

    internal FakeUserService UserService { get; } = new();

    internal static AdminPermissionRegistry Registry() => AdminPermissionRegistry.Build(
        [
            .. AdminBuiltInModules.Permissions,
            .. EvaluatorKit.TestPermissions,
            new("users.customer.read", "users", "PermissionUsersRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
            new("users.customer.block", "users", "PermissionUsersBlock", AdminBuiltInRoles.Admin, Sensitive: true),
            new("users.partner.read", "users", "PermissionUsersRead", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager),
        ],
        [],
        ["customer", "partner"]);
}
