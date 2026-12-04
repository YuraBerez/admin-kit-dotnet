using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AdminKit.IntegrationTests.Accounts;

public sealed class AccountsDataTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Migration_creates_the_account_tables_and_their_constraints()
    {
        using var host = await AccountsHost.CreateAsync(postgres);

        foreach (var table in new[] { "admins", "admin_recovery_codes", "admin_invitations", "admin_tokens", "data_protection_keys" })
        {
            Assert.True(await Sql.TableExistsAsync(host.Database, $"admin.{table}"), table);
        }

        Assert.Equal("uuid[]", await host.ScalarAsync<string>("SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'admin.admin_invitations'::regclass AND attname = 'role_ids'"));
        var bad = await Assert.ThrowsAsync<PostgresException>(() => host.ScalarAsync<int>("""
            INSERT INTO admin.admin_tokens (id, purpose, token_hash, created_at, created_by, expires_at)
            VALUES (gen_random_uuid(), 'other', '\x01', now(), 'system:cli', now()) RETURNING 1
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, bad.SqlState);
    }

    [Fact]
    public async Task One_open_invitation_per_email()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        static string Insert(string revokedAt) => $"""
            INSERT INTO admin.admin_invitations (id, email, normalized_email, role_ids, token_hash, created_at, expires_at, revoked_at)
            VALUES (gen_random_uuid(), 'a@example.com', 'A@EXAMPLE.COM', ARRAY[]::uuid[], gen_random_uuid()::text::bytea, now(), now(), {revokedAt}) RETURNING 1
            """;

        await host.ScalarAsync<int>(Insert("now()"));
        await host.ScalarAsync<int>(Insert("NULL"));
        var second = await Assert.ThrowsAsync<PostgresException>(() => host.ScalarAsync<int>(Insert("NULL")));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, second.SqlState);
    }

    [Fact]
    public async Task Deleting_an_admin_cascades_to_codes_and_tokens_and_keeps_invitations()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        await host.AddRecoveryCodesAsync(id);
        await host.ScalarAsync<int>($"""
            INSERT INTO admin.admin_tokens (id, purpose, admin_id, token_hash, created_at, created_by, expires_at)
            VALUES (gen_random_uuid(), 'password_reset', '{id}', '\x02', now(), 'system:cli', now()) RETURNING 1
            """);
        await host.ScalarAsync<int>($"""
            INSERT INTO admin.admin_invitations (id, email, normalized_email, role_ids, token_hash, created_at, expires_at, created_by)
            VALUES (gen_random_uuid(), 'b@example.com', 'B@EXAMPLE.COM', ARRAY[]::uuid[], '\x03', now(), now(), '{id}') RETURNING 1
            """);

        await host.ScalarAsync<int>("WITH d AS (DELETE FROM admin.admins RETURNING 1) SELECT count(*)::int FROM d");

        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_recovery_codes"));
        Assert.Equal(0L, await host.ScalarAsync<long>("SELECT count(*) FROM admin.admin_tokens"));
        Assert.True(await host.ScalarAsync<bool>("SELECT created_by IS NULL FROM admin.admin_invitations"));
    }

    [Fact]
    public async Task Security_stamp_renews_only_inside_a_unit_of_work()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var stamps = host.Host.Services.GetRequiredService<IAdminSecurityStamp>();
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();
        var before = await host.ScalarAsync<string>("SELECT concat_ws('|', security_stamp, version) FROM admin.admins");

        await Assert.ThrowsAsync<InvalidOperationException>(() => stamps.RenewAsync(id, default));
        Assert.Equal(before, await host.ScalarAsync<string>("SELECT concat_ws('|', security_stamp, version) FROM admin.admins"));

        await Assert.ThrowsAsync<TimeoutException>(() => unit.ExecuteAsync<int>(async ct =>
        {
            await stamps.RenewAsync(id, ct);
            throw new TimeoutException("rolled back");
        }));
        Assert.Equal(before, await host.ScalarAsync<string>("SELECT concat_ws('|', security_stamp, version) FROM admin.admins"));

        await unit.ExecuteAsync(async ct =>
        {
            await stamps.RenewAsync(id, ct);
            return true;
        });
        var after = (await host.ScalarAsync<string>("SELECT concat_ws('|', security_stamp, version) FROM admin.admins")).Split('|');
        Assert.NotEqual(before.Split('|')[0], after[0]);
        Assert.Equal(43, after[0].Length);
        Assert.Equal("1", after[1]);
    }

    [Fact]
    public async Task Version_is_the_concurrency_token_of_an_admin()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var id = await host.CreateAdminAsync();
        var contexts = host.Host.Services.GetRequiredService<AdminDbContextFactory>();
        await using var first = await contexts.CreateAsync();
        await using var second = await contexts.CreateAsync();
        var a = await first.Admins.FindAsync(id);
        var b = await second.Admins.FindAsync(id);
        a!.DisplayName = "First";
        a.Version++;
        await first.SaveChangesAsync();

        b!.DisplayName = "Second";
        b.Version++;

        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Only_an_active_admin_with_the_SuperAdmin_role_counts_as_SuperAdmin()
    {
        using var host = await AccountsHost.CreateAsync(postgres);
        var role = host.Host.Services.GetRequiredService<IAdminSuperAdminRole>();
        var unit = host.Host.Services.GetRequiredService<IAdminUnitOfWork>();

        Assert.False(await unit.ExecuteAsync(role.AnyActiveAsync));
        var adminId = await host.CreateAdminAsync();
        Assert.True(await unit.ExecuteAsync(role.AnyActiveAsync));
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT count(*)::int FROM admin.admin_roles WHERE admin_id = '{adminId}' AND role_id = '{AdminKit.Authorization.AdminBuiltInRoleIds.SuperAdmin}'"));
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = false RETURNING 1) SELECT count(*)::int FROM u");
        Assert.False(await unit.ExecuteAsync(role.AnyActiveAsync));
        await host.ScalarAsync<int>("WITH u AS (UPDATE admin.admins SET is_active = true RETURNING 1) SELECT count(*)::int FROM u");
        await host.ScalarAsync<int>("WITH d AS (DELETE FROM admin.admin_roles RETURNING 1) SELECT count(*)::int FROM d");
        Assert.False(await unit.ExecuteAsync(role.AnyActiveAsync));
    }
}
