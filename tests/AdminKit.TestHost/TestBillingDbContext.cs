using Microsoft.EntityFrameworkCore;
using StoreBilling.Entitlements.EntityFrameworkCore;

namespace AdminKit.TestHost;

/// <summary>A host context with the StoreBilling entitlements tables (prefix <c>billing_</c>), for the setting <c>AdminKit:Billing</c> = <c>ef</c>.</summary>
/// <param name="options">The options.</param>
public sealed class TestBillingDbContext(DbContextOptions<TestBillingDbContext> options) : DbContext(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyStoreBillingEntitlementsForPostgreSql(tablePrefix: "billing_");
}
