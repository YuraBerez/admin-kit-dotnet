using AdminKit.Audit;
using AdminKit.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AdminKit.Data;

/// <summary>
/// The AdminKit tables in schema <c>admin</c> (SQLite: prefix <c>admin_</c>). Create it with
/// <see cref="AdminDbContextFactory"/>. The options carry the <see cref="AdminDbDialect"/>, which adds
/// the settings of its database to the shared model (<see cref="AdminKitDbContextOptions"/>).
/// </summary>
internal sealed class AdminKitDbContext(DbContextOptions<AdminKitDbContext> options) : DbContext(options)
{
    private readonly AdminDbDialect _dialect = AdminKitDbContextOptions.DialectOf(options);

    /// <summary>The dialect of the provider of this context.</summary>
    internal AdminDbDialect Dialect => _dialect;

    internal const string Schema = "admin";
    internal const string MigrationsHistoryTable = "__migrations_history";

    public DbSet<AdminSetting> Settings => Set<AdminSetting>();

    public DbSet<AdminRole> Roles => Set<AdminRole>();

    public DbSet<AdminRolePermission> RolePermissions => Set<AdminRolePermission>();

    public DbSet<AdminRoleAssignment> RoleAssignments => Set<AdminRoleAssignment>();

    public DbSet<AdminCodeRoleSyncState> CodeRoleSync => Set<AdminCodeRoleSyncState>();
    public DbSet<AdminAccount> Admins => Set<AdminAccount>();

    public DbSet<AdminRecoveryCode> RecoveryCodes => Set<AdminRecoveryCode>();

    public DbSet<AdminInvitation> Invitations => Set<AdminInvitation>();

    public DbSet<AdminToken> Tokens => Set<AdminToken>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<AdminAuditEntryRow> AuditEntries => Set<AdminAuditEntryRow>();

    public DbSet<AdminFeatureFlagOverride> FeatureFlagOverrides => Set<AdminFeatureFlagOverride>();

    public DbSet<AdminDashboardPreference> DashboardPreferences => Set<AdminDashboardPreference>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new SnakeCaseNamingConvention());
        _dialect.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<AdminSetting>(setting =>
        {
            setting.HasKey(s => s.Key);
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

        modelBuilder.Entity<AdminRoleAssignment>(assignment =>
        {
            assignment.ToTable("admin_roles");
            assignment.HasKey(a => new { a.AdminId, a.RoleId });
            assignment.HasIndex(a => a.RoleId);
            assignment.HasOne(a => a.Role).WithMany().HasForeignKey(a => a.RoleId).OnDelete(DeleteBehavior.Restrict);
            assignment.HasOne<AdminAccount>().WithMany().HasForeignKey(a => a.AdminId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminCodeRoleSyncState>(state =>
        {
            state.ToTable("code_role_sync", t => t.HasCheckConstraint("ck_code_role_sync_single_row", "id = 1"));
            state.HasKey(s => s.Id);
            state.Property(s => s.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<AdminAccount>(admin =>
        {
            admin.ToTable("admins");
            admin.HasKey(a => a.Id);
            admin.Property(a => a.Id).ValueGeneratedNever();
            admin.HasIndex(a => a.NormalizedEmail).IsUnique();
            admin.Property(a => a.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<AdminRecoveryCode>(code =>
        {
            code.ToTable("admin_recovery_codes");
            code.HasKey(c => c.Id);
            code.Property(c => c.Id).ValueGeneratedNever();
            code.HasOne<AdminAccount>().WithMany().HasForeignKey(c => c.AdminId).OnDelete(DeleteBehavior.Cascade);
            code.HasIndex(c => new { c.AdminId, c.CodeHash }).IsUnique();
        });

        modelBuilder.Entity<AdminInvitation>(invitation =>
        {
            invitation.ToTable("admin_invitations");
            invitation.HasKey(i => i.Id);
            invitation.Property(i => i.Id).ValueGeneratedNever();
            invitation.HasIndex(i => i.TokenHash).IsUnique();
            invitation.HasIndex(i => i.NormalizedEmail).IsUnique().HasFilter("accepted_at IS NULL AND revoked_at IS NULL");
            invitation.HasOne<AdminAccount>().WithMany().HasForeignKey(i => i.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AdminToken>(token =>
        {
            token.ToTable("admin_tokens", t => t.HasCheckConstraint(
                "ck_admin_tokens_purpose", $"purpose IN ('{AdminToken.SetupPurpose}', '{AdminToken.PasswordResetPurpose}')"));
            token.HasKey(t => t.Id);
            token.Property(t => t.Id).ValueGeneratedNever();
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasOne<AdminAccount>().WithMany().HasForeignKey(t => t.AdminId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DataProtectionKey>(key =>
        {
            key.ToTable("data_protection_keys");
            key.HasKey(k => k.Id);
            key.Property(k => k.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<AdminDashboardPreference>(preference =>
        {
            preference.ToTable("dashboard_layout");
            preference.HasKey(p => new { p.AdminId, p.WidgetId });
            preference.Property(p => p.WidgetId).HasMaxLength(AdminDashboardPreference.WidgetIdMaxLength);
            preference.HasOne<AdminAccount>().WithMany().HasForeignKey(p => p.AdminId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminAuditEntryRow>(ConfigureAudit);
        modelBuilder.Entity<AdminFeatureFlagOverride>(ConfigureFeatureFlags);
        _dialect.ConfigureModel(modelBuilder);
    }

    // ADR-0014: one row for each key with an admin value. The dialect adds the store types and the
    // JSON check of the schema column.
    private static void ConfigureFeatureFlags(EntityTypeBuilder<AdminFeatureFlagOverride> flag)
    {
        flag.ToTable("feature_flag_overrides", t =>
        {
            t.HasCheckConstraint("ck_feature_flag_overrides_kind",
                $"kind IN ('{AdminFeatureFlagOverride.DeclaredKind}', '{AdminFeatureFlagOverride.DynamicKind}')");
            t.HasCheckConstraint("ck_feature_flag_overrides_value_type",
                $"value_type IN ({string.Join(", ", AdminFeatureFlagOverride.ValueTypes.Select(v => $"'{v}'"))})");
            t.HasCheckConstraint("ck_feature_flag_overrides_value_schema",
                $"(kind = '{AdminFeatureFlagOverride.DeclaredKind}' AND value_schema IS NULL) OR (kind = '{AdminFeatureFlagOverride.DynamicKind}' AND value_schema IS NOT NULL)");
        });
        flag.HasKey(f => f.Key);
        flag.Property(f => f.Key).HasMaxLength(AdminFeatureFlagOverride.KeyMaxLength);
        flag.Property(f => f.Kind).HasMaxLength(16);
        flag.Property(f => f.ValueType).HasMaxLength(16);
        flag.Property(f => f.Reason).HasMaxLength(AdminFeatureFlagOverride.ReasonMaxLength);
        flag.Property(f => f.UpdatedBy).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
        flag.Property(f => f.Version).IsConcurrencyToken();
    }

    // The guard and the triggers are in the migrations of each provider (SQL); the model has the
    // table only. The dialect adds the store types, the action check and the database time.
    private static void ConfigureAudit(EntityTypeBuilder<AdminAuditEntryRow> audit)
    {
        audit.ToTable(AdminAuditEntryRow.TableName, t =>
        {
            t.HasCheckConstraint("ck_audit_entries_actor_kind",
                $"actor_kind IN ('{AdminAuditValues.ActorAdmin}', '{AdminAuditValues.ActorSystem}', '{AdminAuditValues.ActorAnonymous}')");
            t.HasCheckConstraint("ck_audit_entries_outcome",
                $"outcome IN ('{AdminAuditValues.Succeeded}', '{AdminAuditValues.Failed}', '{AdminAuditValues.Attempted}')");
        });
        audit.HasKey(e => e.Id);

        // Database-generated only: no code path sets the ID or the time. EF Core reads both back.
        audit.Property(e => e.Id).ValueGeneratedOnAdd();
        audit.Property(e => e.OccurredAt).ValueGeneratedOnAdd();
        audit.Property(e => e.ActorKind).HasMaxLength(10);
        audit.Property(e => e.ActorId).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
        audit.Property(e => e.ActorName).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
        audit.Property(e => e.Action).HasMaxLength(AdminAuditEntryRow.ActionMaxLength);
        audit.Property(e => e.Module).HasMaxLength(AdminAuditEntryRow.ModuleMaxLength);
        audit.Property(e => e.TargetType).HasMaxLength(AdminAuditEntryRow.TargetTypeMaxLength);
        audit.Property(e => e.TargetId).HasMaxLength(AdminAuditEntryRow.TargetIdMaxLength);
        audit.Property(e => e.Outcome).HasMaxLength(10);
        audit.Property(e => e.Reason).HasMaxLength(AdminAuditEntryRow.ReasonMaxLength);
        audit.Property(e => e.CorrelationId).HasMaxLength(AdminAuditEntryRow.CorrelationIdMaxLength);

        audit.HasIndex(e => new { e.OccurredAt, e.Id });
        audit.HasIndex(e => new { e.ActorId, e.Id });
        audit.HasIndex(e => new { e.TargetType, e.TargetId, e.Id });
        audit.HasIndex(e => new { e.Module, e.Action, e.Id });
        audit.HasIndex(e => e.CorrelationId);
        audit.HasIndex(e => e.AttemptId).HasFilter("attempt_id IS NOT NULL");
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
