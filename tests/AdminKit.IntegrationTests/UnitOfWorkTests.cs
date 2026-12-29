using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests;

public sealed class UnitOfWorkTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Two_contexts_in_one_unit_commit_together()
    {
        var (unitOfWork, factory, db) = await SetUpAsync();

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await WriteAsync(factory, "a", ct);
            await WriteAsync(factory, "b", ct);
            return true;
        });

        Assert.Equal(2L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Exception_after_two_writes_leaves_no_row()
    {
        var (unitOfWork, factory, db) = await SetUpAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync<bool>(async ct =>
        {
            await WriteAsync(factory, "a", ct);
            await WriteAsync(factory, "b", ct);
            throw new InvalidOperationException("after the writes");
        }));

        Assert.Equal(0L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.settings"));
    }

    [Fact]
    public async Task Context_outside_a_unit_saves_on_its_own()
    {
        var (_, factory, db) = await SetUpAsync();

        await WriteAsync(factory, "a", CancellationToken.None);

        Assert.Equal(1L, await Sql.ScalarAsync(db, "SELECT count(*) FROM admin.settings"));
    }

    private async Task<(IAdminUnitOfWork UnitOfWork, AdminDbContextFactory Factory, string Db)> SetUpAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate");
        var host = AdminKitHosts.Build(o => o.UsePostgreSql(db));
        return (host.Services.GetRequiredService<IAdminUnitOfWork>(), host.Services.GetRequiredService<AdminDbContextFactory>(), db);
    }

    private static async Task WriteAsync(AdminDbContextFactory factory, string key, CancellationToken cancellationToken)
    {
        await using var context = await factory.CreateAsync(cancellationToken);
        context.Settings.Add(new AdminSetting { Key = key, Value = "{\"on\":true}", UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "system:test" });
        await context.SaveChangesAsync(cancellationToken);
    }
}
