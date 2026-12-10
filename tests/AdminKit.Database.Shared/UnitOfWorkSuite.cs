using AdminKit.Authorization;
using AdminKit.Data;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Database.Tests;

/// <summary>The unit of work and the row lock of the dialect on one provider.</summary>
public abstract class UnitOfWorkSuite(IAdminDatabase database)
{
    [Fact]
    public async Task A_unit_commits_its_changes_and_an_exception_rolls_them_back()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        await host.InUnitAsync(async (c, ct) => { c.Settings.Add(Setting("kept")); return await c.SaveChangesAsync(ct); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.InUnitAsync<int>(async (c, ct) =>
        {
            c.Settings.Add(Setting("lost"));
            await c.SaveChangesAsync(ct);
            throw new InvalidOperationException("fail");
        }));

        await using var context = await host.ContextAsync();
        Assert.Equal(["kept"], await context.Settings.Select(s => s.Key).ToListAsync());
    }

    [Fact]
    public async Task A_row_lock_holds_to_the_commit_and_the_second_unit_reads_the_new_row()
    {
        using var host = await DatabaseHost.CreateAsync(database);
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = host.InUnitAsync(async (c, ct) =>
        {
            var role = Assert.Single(await c.Dialect.ForUpdate<AdminRole>(c, (nameof(AdminRole.Id), AdminBuiltInRoleIds.Manager)).AsNoTracking().ToListAsync(ct));
            locked.SetResult();
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            await c.Roles.Where(r => r.Id == role.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Description, "first"), ct);
            return role.Description;
        });
        await locked.Task;
        var second = host.InUnitAsync(async (c, ct) =>
            Assert.Single(await c.Dialect.ForUpdate<AdminRole>(c, (nameof(AdminRole.Id), AdminBuiltInRoleIds.Manager)).AsNoTracking().ToListAsync(ct)).Description);

        Assert.NotEqual("first", await first);
        Assert.Equal("first", await second);
    }

    [Fact]
    public async Task ForUpdate_filters_on_every_column()
    {
        using var host = await DatabaseHost.CreateAsync(database);

        var rows = await host.InUnitAsync((c, ct) => c.Dialect
            .ForUpdate<AdminRole>(c, (nameof(AdminRole.Id), AdminBuiltInRoleIds.Admin), (nameof(AdminRole.Kind), AdminRoleKinds.Custom))
            .AsNoTracking().ToListAsync(ct));
        var row = await host.InUnitAsync((c, ct) => c.Dialect
            .ForUpdate<AdminRole>(c, (nameof(AdminRole.Id), AdminBuiltInRoleIds.Admin), (nameof(AdminRole.Kind), AdminRoleKinds.BuiltIn))
            .AsNoTracking().SingleAsync(ct));

        Assert.Empty(rows);
        Assert.Equal(AdminBuiltInRoleIds.AdminName, row.Name);
    }

    private static AdminSetting Setting(string key) => new() { Key = key, Value = "{}", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "system:test" };
}
