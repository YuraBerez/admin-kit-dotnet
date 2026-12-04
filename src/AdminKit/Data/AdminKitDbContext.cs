using Microsoft.EntityFrameworkCore;

namespace AdminKit.Data;

/// <summary>The AdminKit tables in schema <c>admin</c>. Create it with <see cref="AdminDbContextFactory"/>.</summary>
internal sealed class AdminKitDbContext(DbContextOptions<AdminKitDbContext> options) : DbContext(options)
{
    internal const string Schema = "admin";
    internal const string MigrationsHistoryTable = "__migrations_history";

    public DbSet<AdminSetting> Settings => Set<AdminSetting>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new SnakeCaseNamingConvention());
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<AdminSetting>(setting =>
        {
            setting.HasKey(s => s.Key);
            setting.Property(s => s.Value).HasColumnType("jsonb");
        });
    }
}
