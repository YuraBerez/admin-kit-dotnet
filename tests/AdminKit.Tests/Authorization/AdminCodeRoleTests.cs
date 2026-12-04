using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Tests.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Authorization;

/// <summary>Code roles: <c>o.AddRole</c>, their validation on start, and the fail-closed rule before the sync.</summary>
public sealed class AdminCodeRoleTests
{
    private readonly AdminPermissionRegistry _registry = EvaluatorKit.TestRegistry();

    [Fact]
    public void AddRole_keeps_the_roles_in_order_and_returns_the_options()
    {
        var options = new AdminKitOptions();

        Assert.Same(options, options.AddRole("Support", EvaluatorKit.Read).AddRole("Auditor", EvaluatorKit.Read, EvaluatorKit.Write));

        Assert.Equal(["Support", "Auditor"], options.CodeRoles.Select(r => r.Name));
        Assert.Equal([EvaluatorKit.Read, EvaluatorKit.Write], options.CodeRoles[1].Permissions);
    }

    [Fact]
    public void AddRole_rejects_a_null_permission_list() =>
        Assert.Throws<ArgumentNullException>(() => new AdminKitOptions().AddRole("Support", null!));

    [Fact]
    public void Valid_code_roles_have_no_errors()
    {
        var options = new AdminKitOptions().AddRole("Support", EvaluatorKit.Read, EvaluatorKit.Secret).AddRole("Empty");

        Assert.Empty(AdminCodeRoleRules.Validate(options.CodeRoles, _registry));
    }

    [Theory]
    [InlineData("SuperAdmin")]
    [InlineData("superadmin")]
    [InlineData("ADMIN")]
    [InlineData("manager")]
    public void A_built_in_role_name_is_reserved_in_any_case(string name)
    {
        var errors = AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole(name, EvaluatorKit.Read).CodeRoles, _registry);

        Assert.Contains(errors, e => e.Contains($"'{name}'", StringComparison.Ordinal) && e.Contains("reserved", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Support")]
    [InlineData("Support ")]
    public void An_empty_or_untrimmed_name_is_rejected(string name) =>
        Assert.Single(AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole(name, EvaluatorKit.Read).CodeRoles, _registry));

    [Fact]
    public void A_null_name_is_rejected() =>
        Assert.Single(AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole(null!, EvaluatorKit.Read).CodeRoles, _registry));

    [Fact]
    public void A_name_longer_than_64_characters_is_rejected()
    {
        Assert.Empty(AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole(new string('a', 64)).CodeRoles, _registry));
        Assert.Contains("64", Assert.Single(AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole(new string('a', 65)).CodeRoles, _registry)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_given_twice_in_any_case_is_rejected()
    {
        var errors = AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole("Support", EvaluatorKit.Read).AddRole("SUPPORT").CodeRoles, _registry);

        Assert.Contains("more than once", Assert.Single(errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("test.unknown", "not registered")]
    [InlineData("Not A Name", "not registered")]
    [InlineData(AdminKitPermissions.RolesManage, "SuperAdmin only")]
    public void An_unknown_or_SuperAdmin_only_permission_is_rejected(string permission, string error)
    {
        var errors = AdminCodeRoleRules.Validate(new AdminKitOptions().AddRole("Support", EvaluatorKit.Read, permission).CodeRoles, _registry);

        var message = Assert.Single(errors);
        Assert.Contains("'Support'", message, StringComparison.Ordinal);
        Assert.Contains($"'{permission}'", message, StringComparison.Ordinal);
        Assert.Contains(error, message, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_problem_is_listed()
    {
        var options = new AdminKitOptions().AddRole("Admin", "test.unknown").AddRole("", AdminKitPermissions.AdminsManage);

        Assert.Equal(4, AdminCodeRoleRules.Validate(options.CodeRoles, _registry).Count);
    }

    [Fact]
    public void A_bad_code_role_fails_the_start()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o =>
        {
            o.UseNpgsql("Host=localhost;Database=unused");
            o.TotpIssuer = "Example Admin";
            o.AddRole("Support", "orders.refund");
        });
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);

        Assert.Contains(ex.Failures, f => f.Contains("'orders.refund'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_code_role_gives_no_permissions_until_the_sync_succeeds()
    {
        var kit = new EvaluatorKit();
        var admin = Guid.NewGuid();
        kit.Store.Grant(admin, Guid.NewGuid(), AdminRoleKinds.Code, EvaluatorKit.Read);
        kit.Store.Custom(admin, EvaluatorKit.Write);
        kit.CodeRoles.Ready = false;

        Assert.Equal(AdminForbiddenReason.MissingPermission, await kit.CheckAsync(Principals.Admin(admin), EvaluatorKit.Read));
        Assert.Null(await kit.CheckAsync(Principals.Admin(admin), EvaluatorKit.Write));

        // A set without the code roles is not cached, so each check tries the sync again.
        Assert.Equal(2, kit.CodeRoles.Calls);
        Assert.False(kit.Cache.TryGet(admin, out _));

        kit.CodeRoles.Ready = true;

        Assert.Null(await kit.CheckAsync(Principals.Admin(admin), EvaluatorKit.Read));
        Assert.True(kit.Cache.TryGet(admin, out _));
    }

    [Fact]
    public async Task A_slow_failing_sync_runs_once_other_checks_do_not_wait_and_the_next_try_waits_for_the_back_off()
    {
        var time = new ManualTime();
        var opens = 0;
        var release = new TaskCompletionSource();
        var dataSource = new FakeDataSource
        {
            BeforeOpenAsync = async _ =>
            {
                Interlocked.Increment(ref opens);
                await release.Task;
                throw new TimeoutException("The database does not answer.");
            },
        };
        var source = new AdminKitDataSource(() => dataSource);
        var unitOfWork = new AdminUnitOfWork(source, NullLogger<AdminUnitOfWork>.Instance);
        var logger = new ListLogger<AdminCodeRoleSync>();
        using var sync = new AdminCodeRoleSync(
            Options.Create(new AdminKitOptions().AddRole("Support", EvaluatorKit.Read)),
            unitOfWork,
            new AdminDbContextFactory(source, unitOfWork, NullLoggerFactory.Instance),
            new AdminPermissionCache(time),
            time,
            logger);

        var first = sync.EnsureSyncedAsync(CancellationToken.None);

        // While the first try hangs, another check returns at once and does not start a second try.
        Assert.False(await sync.EnsureSyncedAsync(CancellationToken.None));
        Assert.False(first.IsCompleted);
        release.SetResult();
        Assert.False(await first);
        Assert.Equal(1, opens);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);

        time.Now += AdminCodeRoleSync.RetryDelay - TimeSpan.FromSeconds(1);
        Assert.False(await sync.EnsureSyncedAsync(CancellationToken.None));
        Assert.Equal(1, opens);

        time.Now += TimeSpan.FromSeconds(1);
        Assert.False(await sync.EnsureSyncedAsync(CancellationToken.None));
        Assert.Equal(2, opens);
    }

    [Fact]
    public void The_hash_ignores_the_order_of_roles_and_permissions_but_not_the_content()
    {
        var a = new AdminKitOptions().AddRole("Support", EvaluatorKit.Read, EvaluatorKit.Write).AddRole("Auditor", EvaluatorKit.Read).CodeRoles;
        var b = new AdminKitOptions().AddRole("Auditor", EvaluatorKit.Read).AddRole("Support", EvaluatorKit.Write, EvaluatorKit.Read).CodeRoles;
        var c = new AdminKitOptions().AddRole("Support", EvaluatorKit.Read).AddRole("Auditor", EvaluatorKit.Read).CodeRoles;

        Assert.Equal(AdminCodeRoleSync.Hash(a), AdminCodeRoleSync.Hash(b));
        Assert.NotEqual(AdminCodeRoleSync.Hash(a), AdminCodeRoleSync.Hash(c));
    }
}
