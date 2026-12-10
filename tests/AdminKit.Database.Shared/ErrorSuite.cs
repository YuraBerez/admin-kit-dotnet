using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Database.Tests;

/// <summary>Database errors of one provider and their classification; the account paths that use them.</summary>
public abstract class ErrorSuite(IAdminDatabase database)
{
    [Fact]
    public async Task Duplicate_key_is_a_unique_error()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.Roles.Add(Role("Support"));
            c.Roles.Add(Role("Support"));
            return await c.SaveChangesAsync(ct);
        }));

        Assert.Equal(AdminDbError.Unique, AdminDbErrors.Classify(error));
    }

    [Fact]
    public async Task Missing_reference_is_a_foreign_key_error_and_a_used_row_is_in_use()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await host.CreateAdminAsync();

        var missing = await Assert.ThrowsAsync<DbUpdateException>(() => host.InUnitAsync(async (c, ct) =>
        {
            c.RoleAssignments.Add(new AdminRoleAssignment { AdminId = Guid.NewGuid(), RoleId = AdminBuiltInRoleIds.Admin, AssignedAt = DateTimeOffset.UtcNow, AssignedBy = "system:test" });
            return await c.SaveChangesAsync(ct);
        }));
        var inUse = await Assert.ThrowsAnyAsync<Exception>(() => host.InUnitAsync((c, ct) =>
            c.Roles.Where(r => r.Id == AdminBuiltInRoleIds.SuperAdmin).ExecuteDeleteAsync(ct)));

        Assert.Equal(AdminDbError.ForeignKey, AdminDbErrors.Classify(missing));
        Assert.Equal(AdminDbError.InUse, AdminDbErrors.Classify(inUse, delete: true));
    }

    [Fact]
    public async Task Create_superadmin_with_an_existing_email_exits_with_1()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        await host.CreateAdminAsync("owner@example.com");

        var (code, _) = await host.RunAsync("create-superadmin", "--email", "OWNER@example.com");

        Assert.Equal(1, code);
    }

    [Fact]
    public async Task Parallel_attempts_reserve_at_most_the_limit_and_lock_the_account()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var adminId = await host.CreateAdminAsync();
        var credentials = host.Get<AdminCredentialService>();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => credentials.ReserveAsync(adminId, CancellationToken.None))));

        var max = host.Get<IOptions<AdminKitOptions>>().Value.SignIn.MaxFailedAttempts;
        Assert.Equal(max, results.Count(r => r is not null));
        Assert.Single(results, r => r is { LockedNow: true });
        await using var context = await host.ContextAsync();
        Assert.NotNull(await context.Admins.Where(a => a.Id == adminId).Select(a => a.LockoutEnd).SingleAsync());
    }

    [Fact]
    public async Task Data_protection_keys_are_stored_and_read_in_the_admin_tables()
    {
        using var host = await DatabaseHost.CreateAsync(database, o => o.StoreDataProtectionKeysInAdminSchema());
        var repository = host.Get<IOptions<KeyManagementOptions>>().Value.XmlRepository!;

        repository.StoreElement(new System.Xml.Linq.XElement("key", "one"), "first");
        repository.StoreElement(new System.Xml.Linq.XElement("key", "two"), "second");

        Assert.Equal(["one", "two"], repository.GetAllElements().Select(e => e.Value));
    }

    private static AdminRole Role(string name) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        Kind = AdminRoleKinds.Custom,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        UpdatedBy = "system:test",
        Version = 1,
    };
}
