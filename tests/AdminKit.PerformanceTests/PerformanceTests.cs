using System.Diagnostics;
using System.Globalization;
using System.Text;
using AdminKit.Audit;
using AdminKit.Data;
using AdminKit.Entities;
using AdminKit.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace AdminKit.PerformanceTests;

/// <summary>
/// Opt-in performance harness over a large PostgreSQL database (docs/performance-1x.md). The test is
/// skipped unless <c>ADMINKIT_PERF=1</c> is set, so the solution-wide test run of CI and release does not seed
/// 100 000 rows. It times the hot admin pages and queries with the host tables as a typical host has them
/// (no extra index), then again with the three recommended host indexes. It prints a Markdown table with
/// the rows of the doc and writes it to the file in <c>ADMINKIT_PERF_OUT</c> when that variable is set. Run
/// it with <c>ADMINKIT_PERF=1 dotnet test tests/AdminKit.PerformanceTests</c>.
/// </summary>
[Trait("Category", "Performance")]
public sealed class PerformanceTests(PerfDatabase database, ITestOutputHelper output) : IClassFixture<PerfDatabase>
{
    private const int Runs = 5;

    private static readonly string[] RecommendedIndexes =
    [
        """CREATE INDEX perf_users_created ON "AspNetUsers" ("CreatedAt");""",
        """CREATE INDEX perf_users_last_sign_in ON "AspNetUsers" ("LastSignInAt");""",
        """CREATE INDEX perf_users_lockout ON "AspNetUsers" ("LockoutEnd") WHERE "LockoutEnd" IS NOT NULL;""",
    ];

    [PerfFact]
    public async Task Measure_the_hot_pages_and_queries()
    {
        await using (var seedHost = Build(AdminEntityCount.Exact, countUsers: true))
        {
            await using var scope = seedHost.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PerfDbContext>().Database.EnsureCreatedAsync();
            await scope.ServiceProvider.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        }

        await database.SeedAsync();
        var table = new StringBuilder();
        table.AppendLine(CultureInfo.InvariantCulture, $"Users {database.Users}, orders {database.Orders}, audit entries {database.AuditEntries}. Median of {Runs} runs, milliseconds.");
        table.AppendLine();
        table.AppendLine("| Measure | No host index | Recommended host indexes |");
        table.AppendLine("|---|---:|---:|");

        var without = await RunAllAsync();
        foreach (var index in RecommendedIndexes)
        {
            await database.ExecuteAsync(index);
        }

        await database.ExecuteAsync("ANALYZE;");
        var with = await RunAllAsync();
        foreach (var (name, ms) in without)
        {
            // The recommended indexes are on the host user table only; the other rows have nothing to compare.
            var indexed = name.StartsWith("User list", StringComparison.Ordinal) || name.StartsWith("Dashboard", StringComparison.Ordinal);
            table.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {ms:F1} | {(indexed ? with[name].ToString("F1", CultureInfo.InvariantCulture) : "-")} |");
        }

        var text = table.ToString();
        output.WriteLine(text);
        if (Environment.GetEnvironmentVariable("ADMINKIT_PERF_OUT") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text);
        }
    }

    private static async Task<double> MedianAsync(Func<Task> action)
    {
        await action();
        var times = new List<double>();
        for (var i = 0; i < Runs; i++)
        {
            var watch = Stopwatch.StartNew();
            await action();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        return times[times.Count / 2];
    }

    private async Task<Dictionary<string, double>> RunAllAsync()
    {
        var results = new Dictionary<string, double>();
        var unique = 0;

        foreach (var count in new[] { true, false })
        {
            await using var host = Build(AdminEntityCount.Exact, count);
            results[$"User list, page 1 ({(count ? "exact count" : "no count")})"] = await MedianAsync(async () =>
            {
                await using var scope = host.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IAdminUserService>().SearchAsync(UserType(scope), new AdminUserQuery { PageSize = 25 });
            });
            if (count)
            {
                results["User list, search \"user99\""] = await MedianAsync(async () =>
                {
                    await using var scope = host.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IAdminUserService>().SearchAsync(UserType(scope), new AdminUserQuery { PageSize = 25, Search = "user99" });
                });
            }
        }

        await using (var host = Build(AdminEntityCount.Exact, countUsers: true))
        {
            // A new widget ID per run: the cache starts cold, as on the first dashboard load after the cache expires.
            async Task Stats(Func<AdminUserStatsReader, string, AdminUserType, Task> read)
            {
                await using var scope = host.CreateAsyncScope();
                await read(scope.ServiceProvider.GetRequiredService<AdminUserStatsReader>(), "perf" + Interlocked.Increment(ref unique), UserType(scope));
            }

            results["Dashboard: new users widget"] = await MedianAsync(() => Stats((r, id, t) => r.NewAsync(id, t)));
            results["Dashboard: active users widget"] = await MedianAsync(() => Stats((r, id, t) => r.ActiveAsync(id, t)));
            results["Dashboard: blocked users count"] = await MedianAsync(() => Stats((r, id, t) => r.BlockedAsync(id, t)));
            results["Dashboard: unconfirmed email count"] = await MedianAsync(() => Stats((r, id, t) => r.UnconfirmedAsync(id, t)));
            results["Dashboard: latest users"] = await MedianAsync(() => Stats((r, id, t) => r.LatestAsync(id, t)));
            results["Dashboard: all user widgets"] = await MedianAsync(() => Stats(async (r, id, t) =>
            {
                await r.NewAsync(id, t);
                await r.ActiveAsync(id, t);
                await r.BlockedAsync(id, t);
                await r.UnconfirmedAsync(id, t);
                await r.LatestAsync(id, t);
            }));
        }

        await using (var host = Build(AdminEntityCount.Exact, countUsers: true))
        {
            results["Entity list, page 1 (exact count)"] = await MedianAsync(() => EntityPageAsync(host, 0, null));
            results["Entity list, filter status (exact count)"] = await MedianAsync(() => EntityPageAsync(host, 0, null, "paid"));
            results["Entity list, search (exact count)"] = await MedianAsync(() => EntityPageAsync(host, 0, "customer 4"));
        }

        await using (var host = Build(AdminEntityCount.None, countUsers: true))
        {
            results["Entity list, filter status (no count)"] = await MedianAsync(() => EntityPageAsync(host, 0, null, "paid"));
            results["Entity list, page 1000 (no count)"] = await MedianAsync(() => EntityPageAsync(host, 1000, null));
        }

        await using (var host = Build(AdminEntityCount.Exact, countUsers: true))
        {
            results["Audit log, newest page"] = await MedianAsync(() => AuditPageAsync(host, null));
            var middle = new AdminAuditCursor(DateTimeOffset.UtcNow.AddSeconds(-database.AuditEntries / 2), database.AuditEntries / 2);
            results["Audit log, page from the middle"] = await MedianAsync(() => AuditPageAsync(host, middle));
        }

        return results;
    }

    private static async Task EntityPageAsync(ServiceProvider host, int pageIndex, string? search, string? status = null)
    {
        await using var scope = host.CreateAsyncScope();
        var order = scope.ServiceProvider.GetRequiredService<AdminEntityCatalog>().Find("order")!;
        await order.QueryAsync(scope.ServiceProvider, new AdminEntityQuery { PageSize = 25, PageIndex = pageIndex, Search = search, Filters = status is null ? new Dictionary<string, AdminEntityFilterValue>() : new Dictionary<string, AdminEntityFilterValue> { ["status"] = new(status, null, null) } }, CancellationToken.None);
    }

    private static async Task AuditPageAsync(ServiceProvider host, AdminAuditCursor? cursor)
    {
        await using var scope = host.CreateAsyncScope();
        var context = await scope.ServiceProvider.GetRequiredService<AdminDbContextFactory>().CreateAsync();
        await using (context)
        {
            var request = new AdminAuditPageRequest(new AdminAuditFilter(), 25, cursor);
            _ = await AdminAuditReader.PageQuery(context, request, DateTimeOffset.UtcNow).Take(26).ToListAsync();
        }
    }

    private static AdminUserType UserType(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<AdminUserTypeCatalog>().Find("customer")!;

    private ServiceProvider Build(AdminEntityCount count, bool countUsers)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddMemoryCache();
        services.AddDbContext<PerfDbContext>(o => o.UseNpgsql(database.ConnectionString));
        services.AddIdentityCore<PerfUser>().AddEntityFrameworkStores<PerfDbContext>();
        services.AddAdminKit(o =>
        {
            o.UsePostgreSql(database.ConnectionString);
            o.TotpIssuer = "Example Admin";
        })
            .AddIdentityUsers<PerfUser>("customer", u => true, o =>
            {
                o.Type.DisplayName = "Customers";
                o.CreatedAt = u => u.CreatedAt;
                o.LastSignInAt = u => u.LastSignInAt;
                o.CountTotal = countUsers;
            })
            .AddEntity<PerfDbContext, PerfOrder>("order", e =>
            {
                e.DisplayName = "Orders";
                e.Count = count;
                e.Column(x => x.Id).Sort();
                e.Column(x => x.Customer).Search();
                e.Column(x => x.Status).Filter();
                e.Column(x => x.PlacedAt).Sort();
            });
        services.AddSingleton<IAdminAuthorization, AllowAllAuthorization>();
        return services.BuildServiceProvider();
    }

    private sealed class AllowAllAuthorization : IAdminAuthorization
    {
        public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
