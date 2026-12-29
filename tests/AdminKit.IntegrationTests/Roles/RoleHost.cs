using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.Roles;
using AdminKit.Security;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AdminKit.IntegrationTests.Roles;

/// <summary>A host with the role services on a migrated database, and scopes that stand for a signed-in admin.</summary>
internal sealed class RoleHost : IDisposable
{
    private RoleHost(string db, IHost host)
    {
        Db = db;
        Host = host;
    }

    public string Db { get; }

    public IHost Host { get; }

    public RecordingAuditHook Audit => Host.Services.GetRequiredService<RecordingAuditHook>();

    public CountingStamp Stamps => Host.Services.GetRequiredService<CountingStamp>();

    public AdminPermissionCache Cache => Host.Services.GetRequiredService<AdminPermissionCache>();

    public AdminPermissionsChanged Changes => Host.Services.GetRequiredService<AdminPermissionsChanged>();

    public AdminUnitOfWork UnitOfWork => Host.Services.GetRequiredService<AdminUnitOfWork>();

    /// <summary>A new migrated database and a host on it.</summary>
    /// <param name="postgres">The container.</param>
    /// <param name="open">
    /// True: a test registry in which <c>roles.manage</c>, <c>admins.manage</c> and <c>settings.manage</c>
    /// are not SuperAdmin only, so a custom role can hold them and rules E4 to E8 are reachable.
    /// </param>
    /// <param name="configure">More options, for example code roles.</param>
    /// <param name="recordAudit">True: a recording role audit hook; false: the real hook that writes to <c>audit_entries</c>.</param>
    public static async Task<RoleHost> CreateAsync(PostgresFixture postgres, bool open = false, Action<AdminKitOptions>? configure = null, bool recordAudit = true)
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return On(db, open, configure, recordAudit: recordAudit);
    }

    /// <summary>A second host on the same database (another instance).</summary>
    public static RoleHost On(string db, bool open = false, Action<AdminKitOptions>? configure = null, TimeProvider? time = null, bool recordAudit = true) =>
        new(db, AdminKitHosts.Build(
            o =>
            {
                o.UsePostgreSql(db);
                configure?.Invoke(o);
            },
            services =>
            {
                if (time is not null)
                {
                    services.AddSingleton(time);
                }

                if (open)
                {
                    services.AddSingleton(sp =>
                    {
                        var catalog = sp.GetRequiredService<AdminModuleCatalog>();
                        return AdminPermissionRegistry.Build(catalog.Permissions.Select(p => p with { SuperAdminOnly = false }), catalog.PageAssemblies);
                    });
                }

                if (recordAudit)
                {
                    services.AddSingleton<RecordingAuditHook>();
                    services.AddSingleton<IAdminRoleAuditHook>(sp => sp.GetRequiredService<RecordingAuditHook>());
                }
                services.AddSingleton(sp => new CountingStamp(ActivatorUtilities.CreateInstance<Auth.AdminSecurityStamp>(sp)));
                services.AddSingleton<Auth.IAdminSecurityStamp>(sp => sp.GetRequiredService<CountingStamp>());
            },
            modules => modules.AddModule(new TestAdminModule(AdminBuiltInRoles.None, secretSensitive: true))));

    /// <summary>A DI scope with the admin signed in, as a request or a circuit.</summary>
    public AdminScope As(Guid adminId, bool mfa = true, Guid? sessionId = null)
    {
        var scope = Host.Services.CreateScope();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, adminId.ToString()), new(AdminClaims.Amr, AdminClaims.Password) };
        if (mfa)
        {
            claims.Add(new Claim(AdminClaims.Amr, AdminClaims.Mfa));
        }

        if (sessionId is { } sid)
        {
            claims.Add(new Claim(AdminClaims.SessionId, sid.ToString()));
        }

        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return new AdminScope(scope);
    }

    /// <summary>A scope without a signed-in admin (an anonymous request, such as an invitation accept).</summary>
    public AdminScope Anonymous() => new(Host.Services.CreateScope());

    public Task<long> CountAsync(string sql) => ScalarAsync<long>(sql);

    public async Task<T> ScalarAsync<T>(string sql) => (T)(await Sql.ScalarAsync(Db, sql))!;

    /// <summary>The role IDs of an admin, sorted.</summary>
    public async Task<IReadOnlyList<Guid>> RolesOfAsync(Guid adminId)
    {
        var text = await ScalarAsync<string>($"SELECT coalesce(string_agg(role_id::text, ',' ORDER BY role_id), '') FROM admin.admin_roles WHERE admin_id = '{adminId}'");
        return text.Length == 0 ? [] : [.. text.Split(',').Select(Guid.Parse)];
    }

    /// <summary>The permissions of a role, sorted, joined with commas.</summary>
    public Task<string> PermissionsOfAsync(Guid roleId) =>
        ScalarAsync<string>($"SELECT coalesce(string_agg(permission, ',' ORDER BY permission), '') FROM admin.role_permissions WHERE role_id = '{roleId}'");

    /// <summary>A fingerprint of every role, permission and assignment row, to show that a denied call changed nothing.</summary>
    public Task<string> SnapshotAsync() => ScalarAsync<string>("""
        SELECT concat_ws('|',
            (SELECT string_agg(concat_ws(':', id, name, description, kind, version, code_removed_at), ',' ORDER BY id) FROM admin.roles),
            (SELECT string_agg(role_id || ':' || permission, ',' ORDER BY role_id, permission) FROM admin.role_permissions),
            (SELECT string_agg(admin_id || ':' || role_id, ',' ORDER BY admin_id, role_id) FROM admin.admin_roles),
            (SELECT string_agg(id || ':' || security_stamp || ':' || is_active, ',' ORDER BY id) FROM admin.admins))
        """);

    public void Dispose() => Host.Dispose();
}

/// <summary>A scope of one admin with the role services.</summary>
internal sealed class AdminScope(IServiceScope scope) : IDisposable
{
    public IAdminRoleService Roles => scope.ServiceProvider.GetRequiredService<IAdminRoleService>();

    public IAdminRoleAssignmentService Assignments => scope.ServiceProvider.GetRequiredService<IAdminRoleAssignmentService>();

    public AdminKit.Audit.IAdminAuditReader AuditReader => scope.ServiceProvider.GetRequiredService<AdminKit.Audit.IAdminAuditReader>();

    public IAdminAuthorization Authorization => scope.ServiceProvider.GetRequiredService<IAdminAuthorization>();

    public IAdminUnitOfWork UnitOfWork => scope.ServiceProvider.GetRequiredService<IAdminUnitOfWork>();

    public AdminKit.Accounts.IAdminManagementService Admins => scope.ServiceProvider.GetRequiredService<AdminKit.Accounts.IAdminManagementService>();

    public AdminKit.Accounts.IAdminSessionService Sessions => scope.ServiceProvider.GetRequiredService<AdminKit.Accounts.IAdminSessionService>();

    public IAdminActorResolver Actors => scope.ServiceProvider.GetRequiredService<IAdminActorResolver>();

    public AdminKit.Accounts.AdminLinkService Links => scope.ServiceProvider.GetRequiredService<AdminKit.Accounts.AdminLinkService>();

    public void Dispose() => scope.Dispose();
}

/// <summary>Keeps every audit call of the role hook.</summary>
internal sealed class RecordingAuditHook : IAdminRoleAuditHook
{
    private readonly List<object> _entries = [];

    public IReadOnlyList<AdminRoleChange> Changes
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries.OfType<AdminRoleChange>()];
            }
        }
    }

    public IReadOnlyList<AdminRoleAssignmentChange> Assignments
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries.OfType<AdminRoleAssignmentChange>()];
            }
        }
    }

    public Task OnRoleChangedAsync(AdminRoleChange change, CancellationToken cancellationToken)
    {
        lock (_entries)
        {
            _entries.Add(change);
        }

        return Task.CompletedTask;
    }

    public Task OnRolesAssignedAsync(AdminRoleAssignmentChange change, CancellationToken cancellationToken)
    {
        lock (_entries)
        {
            _entries.Add(change);
        }

        return Task.CompletedTask;
    }
}

/// <summary>The real security stamp, with a count of the renewals.</summary>
internal sealed class CountingStamp(Auth.IAdminSecurityStamp inner) : Auth.IAdminSecurityStamp
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public async Task RenewAsync(Guid adminId, CancellationToken cancellationToken)
    {
        await inner.RenewAsync(adminId, cancellationToken);
        Interlocked.Increment(ref _count);
    }

    public async Task RenewSessionsAsync(Guid adminId, CancellationToken cancellationToken)
    {
        await inner.RenewSessionsAsync(adminId, cancellationToken);
        Interlocked.Increment(ref _count);
    }
}
