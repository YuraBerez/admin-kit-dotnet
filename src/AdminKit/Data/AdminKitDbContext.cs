using AdminKit.Authorization;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Data;

/// <summary>The AdminKit tables in schema <c>admin</c>. Create it with <see cref="AdminDbContextFactory"/>.</summary>
internal sealed class AdminKitDbContext(DbContextOptions<AdminKitDbContext> options) : DbContext(options)
{
    internal const string Schema = "admin";
    internal const string MigrationsHistoryTable = "__migrations_history";

    public DbSet<AdminSetting> Settings => Set<AdminSetting>();

    public DbSet<AdminRole> Roles => Set<AdminRole>();

    public DbSet<AdminRolePermission> RolePermissions => Set<AdminRolePermission>();

    public DbSet<AdminRoleAssignment> RoleAssignments => Set<AdminRoleAssignment>();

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

        modelBuilder.Entity<AdminRole>(role =>
        {
            role.ToTable("roles", t => t.HasCheckConstraint(
                "ck_roles_kind", $"kind IN ('{AdminRoleKinds.BuiltIn}', '{AdminRoleKinds.Code}', '{AdminRoleKinds.Custom}')"));
            role.HasKey(r => r.Id);
            role.HasIndex(r => r.NormalizedName).IsUnique();
            role.Property(r => r.Version).IsConcurrencyToken();
            role.HasMany(r => r.Permissions).WithOne().HasForeignKey(p => p.RoleId).OnDelete(DeleteBehavior.Cascade);
            role.HasData(BuiltInRole(AdminBuiltInRoleIds.SuperAdmin, AdminBuiltInRoleIds.SuperAdminName, "Every permission."),
                BuiltInRole(AdminBuiltInRoleIds.Admin, AdminBuiltInRoleIds.AdminName, "The permissions that modules grant to Admin."),
                BuiltInRole(AdminBuiltInRoleIds.Manager, AdminBuiltInRoleIds.ManagerName, "The permissions that modules grant to Manager."));
        });

        modelBuilder.Entity<AdminRolePermission>(permission =>
        {
            permission.ToTable("role_permissions");
            permission.HasKey(p => new { p.RoleId, p.Permission });
        });

        // The foreign key admin_id -> admins.id comes with the PR that merges second of #4 and #5.
        modelBuilder.Entity<AdminRoleAssignment>(assignment =>
        {
            assignment.ToTable("admin_roles");
            assignment.HasKey(a => new { a.AdminId, a.RoleId });
            assignment.HasIndex(a => a.RoleId);
            assignment.HasOne(a => a.Role).WithMany().HasForeignKey(a => a.RoleId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static readonly DateTimeOffset SeedTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static AdminRole BuiltInRole(Guid id, string name, string description) => new()
    {
        Id = id,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        Description = description,
        Kind = AdminRoleKinds.BuiltIn,
        CreatedAt = SeedTime,
        UpdatedAt = SeedTime,
        UpdatedBy = "system:migrate",
        Version = 1,
    };
}
