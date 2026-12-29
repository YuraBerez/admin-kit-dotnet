using System.Globalization;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.IntegrationTests.Audit;
using AdminKit.IntegrationTests.Infrastructure;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.TestModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AdminKit.IntegrationTests.Modules;

/// <summary>
/// Module actions with the real runner, authorization, unit of work and audit log on PostgreSQL:
/// the permission is checked against the database for every target, and each target gets an
/// attempted entry and a result entry from the result of the action.
/// </summary>
public sealed class ModuleActionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Read = "acts.read";

    private const string Pairs = """
        SELECT coalesce(string_agg(concat_ws(':', a.target_id, a.outcome, r.outcome, r.reason), ',' ORDER BY a.id), '')
        FROM admin.audit_entries a
        LEFT JOIN admin.audit_entries r ON r.attempt_id = a.id
        WHERE a.outcome = 'attempted' AND a.action LIKE 'acts.%'
        """;

    [Fact]
    public void Invalid_actions_stop_the_start_with_every_problem()
    {
        using var host = new TestHostFactory(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:AdminKit"] = "Host=localhost;Database=unused",
                ["AdminKit:SkipAuditStartCheck"] = "true",
            },
            services => services.AddAdminModule(new Module("bad", b => b
                .AddPermission("bad.read", "Read", AdminBuiltInRoles.None)
                .AddAction(Action("other.block", "bad.read"))
                .AddAction(Action("bad.block", "bad.unknown"))
                .AddAction(Action("bad.bulk", "bad.read", scope: 0))
                .AddAction(new AdminActionDefinition<string> { Id = "bad.ship", Title = "Ship", Permission = "bad.read", RunAsync = (_, _) => Task.FromResult(AdminActionResult.Success()) }))));

        var message = Assert.Throws<OptionsValidationException>(() => host.CreateClient().Dispose()).Message;

        Assert.Contains("the action 'other.block' does not start with the module ID.", message, StringComparison.Ordinal);
        Assert.Contains("the action 'bad.block' needs the permission 'bad.unknown', which is not registered.", message, StringComparison.Ordinal);
        Assert.Contains("the action 'bad.bulk' has the scope '0', which is not valid.", message, StringComparison.Ordinal);
        Assert.Contains($"the action 'bad.ship' has the target type {typeof(string).FullName}.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_success_and_a_returned_failure_are_audited_from_the_result_with_attempt_id_and_after()
    {
        var (db, host, adminId, _) = await SetUpAsync(
            Action("acts.block", run: (c, _) => Task.FromResult(c.Target.UserId == "1"
                ? AdminActionResult.Success(new { Blocked = true, Token = "t-1" })
                : AdminActionResult.Failure("AlreadyBlocked", new { Blocked = true }))));
        using (host)
        {
            using var scope = Scope(host, adminId);
            var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();

            Assert.Equal(AdminActionStatus.Succeeded, (await runner.RunAsync("acts.block", new("customer", "1"), "fraud")).Status);
            Assert.Equal(AdminActionStatus.Failed, (await runner.RunAsync("acts.block", new("customer", "2"), "fraud")).Status);

            Assert.Equal("1:attempted:succeeded:fraud,2:attempted:failed:AlreadyBlocked", await Sql.ScalarAsync(db.Superuser, Pairs));
            Assert.Equal(4L, await Sql.ScalarAsync(db.Superuser, $"""
                SELECT count(*) FROM admin.audit_entries
                WHERE action = 'acts.block' AND target_type = 'customer' AND actor_id = '{adminId}'
                """));
            Assert.Equal(2L, await Sql.ScalarAsync(db.Superuser, """
                SELECT count(*) FROM admin.audit_entries WHERE outcome <> 'attempted' AND (after->>'Blocked')::boolean
                """));
            Assert.Equal("***", await Sql.ScalarAsync(db.Superuser, "SELECT after->>'Token' FROM admin.audit_entries WHERE target_id = '1' AND outcome = 'succeeded'"));
        }
    }

    [Fact]
    public async Task An_exception_is_audited_as_failed_and_the_admin_gets_a_general_error()
    {
        var (db, host, adminId, _) = await SetUpAsync(Action("acts.block", run: (_, _) => throw new TimeoutException("secret=abc")));
        using (host)
        {
            using var scope = Scope(host, adminId);

            var run = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunAsync("acts.block", new("customer", "1"), null);

            Assert.Equal(AdminActionStatus.Error, run.Status);
            Assert.Equal("1:attempted:failed:TimeoutException", await Sql.ScalarAsync(db.Superuser, Pairs));
        }
    }

    [Fact]
    public async Task A_revoke_during_a_bulk_run_denies_the_next_targets_from_the_database()
    {
        string? superuser = null;
        Guid roleId = default;
        var (db, host, adminId, role) = await SetUpAsync(Action("acts.block", scope: AdminActionScope.Bulk, run: async (c, _) =>
        {
            await RoleRows.RevokeAsync(superuser!, roleId, Read);
            return AdminActionResult.Success();
        }));
        superuser = db.Superuser;
        roleId = role;
        using (host)
        {
            using var scope = Scope(host, adminId);
            var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();

            // The view path caches the grant (10 seconds); the runner must not use it.
            Assert.True(await scope.ServiceProvider.GetRequiredService<IAdminAuthorization>().HasPermissionAsync(Read));
            var bulk = await runner.RunBulkAsync("acts.block", [new("customer", "1"), new("customer", "2"), new("customer", "3")], null);

            Assert.Equal([AdminActionStatus.Succeeded, AdminActionStatus.Forbidden, AdminActionStatus.Forbidden], bulk.Runs.Select(r => r.Status));
            Assert.Equal("1:attempted:succeeded", await Sql.ScalarAsync(db.Superuser, Pairs));
        }
    }

    [Fact]
    public async Task A_bulk_run_over_100_targets_and_a_row_only_action_in_bulk_are_refused_and_write_nothing()
    {
        var calls = 0;
        var (db, host, adminId, _) = await SetUpAsync(
            Action("acts.bulk", scope: AdminActionScope.Bulk, run: (_, _) => { calls++; return Task.FromResult(AdminActionResult.Success()); }),
            Action("acts.row", run: (_, _) => { calls++; return Task.FromResult(AdminActionResult.Success()); }));
        using (host)
        {
            using var scope = Scope(host, adminId);
            var runner = scope.ServiceProvider.GetRequiredService<AdminActionRunner>();
            var targets = Enumerable.Range(0, 101).Select(i => new AdminUserRef("customer", i.ToString(CultureInfo.InvariantCulture))).ToList();

            Assert.Equal(AdminActionRefusal.BulkLimit, (await runner.RunBulkAsync("acts.bulk", targets, null)).Refusal);
            Assert.Equal(AdminActionRefusal.Scope, (await runner.RunBulkAsync("acts.row", targets[..2], null)).Refusal);
            Assert.Equal(AdminActionRefusal.Scope, (await runner.RunAsync("acts.bulk", targets[0], null)).Refusal);

            Assert.Equal(0, calls);
            Assert.Equal(0L, await Sql.ScalarAsync(db.Superuser, "SELECT count(*) FROM admin.audit_entries WHERE action LIKE 'acts.%'"));
        }
    }

    [Fact]
    public async Task A_cancel_audits_the_current_target_as_failed_and_runs_no_other()
    {
        using var cancel = new CancellationTokenSource();
        var (db, host, adminId, _) = await SetUpAsync(Action("acts.block", scope: AdminActionScope.Bulk, run: async (_, ct) =>
        {
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return AdminActionResult.Success();
        }));
        using (host)
        {
            using var scope = Scope(host, adminId);

            var bulk = await scope.ServiceProvider.GetRequiredService<AdminActionRunner>().RunBulkAsync("acts.block", [new("customer", "1"), new("customer", "2")], null, cancel.Token);

            Assert.Equal(1, bulk.NotRun);
            Assert.Equal("1:attempted:failed:OperationCanceledException", await Sql.ScalarAsync(db.Superuser, Pairs));
        }
    }

    [Fact]
    public async Task Every_catalog_action_is_denied_without_its_permission_and_runs_with_it()
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        using var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime), modules: m => m.AddModule<TestAdminModule>());
        var catalog = host.Services.GetRequiredService<AdminModuleCatalog>();
        Assert.NotEmpty(catalog.Actions);
        foreach (var action in catalog.Actions)
        {
            var scope = action.Action.Scope.HasFlag(AdminActionScope.Row) ? AdminActionScope.Row : AdminActionScope.Bulk;
            var target = new AdminUserRef(action.Action.UserType ?? "customer", "1");
            var other = await RoleRows.AdminWithAsync(db.Superuser, "roles.manage");
            var holder = await RoleRows.AdminWithAsync(db.Superuser, action.Action.Permission);

            Assert.Equal(AdminActionStatus.Forbidden, await StatusAsync(host, Guid.NewGuid(), action.Action.Id, scope, target));
            Assert.Equal(AdminActionStatus.Forbidden, await StatusAsync(host, other, action.Action.Id, scope, target));
            Assert.NotEqual(AdminActionStatus.Forbidden, await StatusAsync(host, holder, action.Action.Id, scope, target));
        }
    }

    private static async Task<AdminActionStatus> StatusAsync(IHost host, Guid adminId, string actionId, AdminActionScope scope, AdminUserRef target)
    {
        using var circuit = Scope(host, adminId, mfa: true);
        var runner = circuit.ServiceProvider.GetRequiredService<AdminActionRunner>();
        return scope == AdminActionScope.Row
            ? (await runner.RunAsync(actionId, target, "deny matrix")).Status
            : Assert.Single((await runner.RunBulkAsync(actionId, [target], "deny matrix")).Runs).Status;
    }

    private async Task<(AuditDatabase Db, IHost Host, Guid AdminId, Guid RoleId)> SetUpAsync(params AdminActionDefinition<AdminUserRef>[] actions)
    {
        var db = await AuditDatabase.CreateAsync(postgres);
        var host = AdminKitHosts.Build(o => o.UsePostgreSql(db.Runtime), modules: m => m.AddModule(new Module("acts", b =>
        {
            b.AddPermission(Read, "Read", AdminBuiltInRoles.None);
            foreach (var action in actions)
            {
                b.AddAction(action);
            }
        })));
        var roleId = await RoleRows.CreateCustomAsync(db.Superuser, Read);
        var adminId = Guid.NewGuid();
        await RoleRows.AssignAsync(db.Superuser, adminId, roleId);
        return (db, host, adminId, roleId);
    }

    private static AdminActionDefinition<AdminUserRef> Action(
        string id,
        string permission = Read,
        AdminActionScope scope = AdminActionScope.Row,
        Func<AdminActionContext<AdminUserRef>, CancellationToken, Task<AdminActionResult>>? run = null) => new()
        {
            Id = id,
            Title = "Block",
            Permission = permission,
            Scope = scope,
            RunAsync = run ?? ((_, _) => Task.FromResult(AdminActionResult.Success())),
        };

    /// <summary>A DI scope with a signed-in admin, as a circuit.</summary>
    private static IServiceScope Scope(IHost host, Guid adminId, bool mfa = false)
    {
        var scope = host.Services.CreateScope();
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, adminId.ToString())];
        if (mfa)
        {
            claims.Add(new Claim(AdminSessionClaims.AuthenticationMethod, AdminSessionClaims.Mfa));
        }

        scope.ServiceProvider.GetRequiredService<AdminAuthenticationState>().Set(new ClaimsPrincipal(new ClaimsIdentity(claims, AdminKitAuthentication.Scheme)));
        return scope;
    }

    private sealed class Module(string id, Action<IAdminModuleBuilder> configure) : IAdminModule
    {
        public string Id => id;

        public string DisplayName => "Actions";

        public void Configure(IAdminModuleBuilder builder) => configure(builder);
    }
}
