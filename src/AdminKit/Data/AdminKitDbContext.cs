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

    public DbSet<AdminSession> Sessions => Set<AdminSession>();

    public DbSet<AdminMcpToken> McpTokens => Set<AdminMcpToken>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<AdminAuditEntryRow> AuditEntries => Set<AdminAuditEntryRow>();

    public DbSet<AdminFeatureFlagOverride> FeatureFlagOverrides => Set<AdminFeatureFlagOverride>();

    public DbSet<AdminQuiz> Quizzes => Set<AdminQuiz>();

    public DbSet<AdminQuizStep> QuizSteps => Set<AdminQuizStep>();

    public DbSet<AdminQuizSnapshot> QuizSnapshots => Set<AdminQuizSnapshot>();

    public DbSet<AdminQuizSession> QuizSessions => Set<AdminQuizSession>();

    public DbSet<AdminChallengeProgram> ChallengePrograms => Set<AdminChallengeProgram>();

    public DbSet<AdminChallengeDay> ChallengeDays => Set<AdminChallengeDay>();

    public DbSet<AdminChallengeSnapshot> ChallengeSnapshots => Set<AdminChallengeSnapshot>();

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

        modelBuilder.Entity<AdminSession>(session =>
        {
            session.ToTable("admin_sessions");
            session.HasKey(x => x.Id);
            session.Property(x => x.Id).ValueGeneratedNever();
            session.Property(x => x.Device).HasMaxLength(AdminSession.DeviceMaxLength);
            session.Property(x => x.IpSummary).HasMaxLength(AdminSession.IpMaxLength);
            session.Property(x => x.RevokedBy).HasMaxLength(64);
            session.HasIndex(x => new { x.AdminId, x.ExpiresAt });
            session.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.AdminId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AdminMcpToken>(token =>
        {
            token.ToTable("mcp_tokens");
            token.HasKey(x => x.Id);
            token.Property(x => x.Id).ValueGeneratedNever();
            token.Property(x => x.Name).HasMaxLength(AdminMcpToken.NameMaxLength);
            token.Property(x => x.Prefix).HasMaxLength(AdminMcpToken.PrefixLength);
            token.Property(x => x.LastUsedIp).HasMaxLength(AdminMcpToken.IpMaxLength);
            token.Property(x => x.RevokedBy).HasMaxLength(64);
            token.Property(x => x.TokenStamp).HasColumnName("security_stamp");
            token.HasIndex(x => x.TokenHash).IsUnique();
            token.HasIndex(x => new { x.AdminId, x.ExpiresAt });
            token.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.AdminId).OnDelete(DeleteBehavior.Cascade);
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
        ConfigureQuiz(modelBuilder);
        ConfigureChallenges(modelBuilder);
        _dialect.ConfigureModel(modelBuilder);
    }

    // ADR-0021: the quiz tables. The dialect adds the JSON store types, the JSON checks and the binary key collation.
    private static void ConfigureQuiz(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdminQuiz>(quiz =>
        {
            quiz.ToTable("quizzes", t =>
            {
                t.HasCheckConstraint("ck_quizzes_state", $"state IN ('{AdminQuiz.DraftState}', '{AdminQuiz.PublishedState}')");
                t.HasCheckConstraint("ck_quizzes_published_version",
                    $"(state = '{AdminQuiz.DraftState}' AND published_version IS NULL) OR (state = '{AdminQuiz.PublishedState}' AND published_version IS NOT NULL)");
            });
            quiz.HasKey(q => q.Id);
            quiz.Property(q => q.Id).ValueGeneratedNever();
            quiz.HasIndex(q => q.Key).IsUnique();
            quiz.Property(q => q.Key).HasMaxLength(AdminQuiz.KeyMaxLength);
            quiz.Property(q => q.Title).HasMaxLength(AdminQuiz.TitleMaxLength);
            quiz.Property(q => q.State).HasMaxLength(16);
            quiz.Property(q => q.UpdatedBy).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
            quiz.Property(q => q.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<AdminQuizStep>(step =>
        {
            step.ToTable("quiz_steps", t =>
            {
                t.HasCheckConstraint("ck_quiz_steps_type", $"type IN ({string.Join(", ", AdminQuizStep.Types.Select(v => $"'{v}'"))})");
                t.HasCheckConstraint("ck_quiz_steps_field_key",
                    $"(type = '{AdminQuizStep.InfoType}' AND field_key IS NULL) OR (type <> '{AdminQuizStep.InfoType}' AND field_key IS NOT NULL)");
            });
            step.HasKey(s => s.Id);
            step.Property(s => s.Id).ValueGeneratedNever();
            step.HasOne<AdminQuiz>().WithMany().HasForeignKey(s => s.QuizId).OnDelete(DeleteBehavior.Cascade);
            step.HasIndex(s => new { s.QuizId, s.Position });
            step.HasIndex(s => new { s.QuizId, s.FieldKey }).IsUnique().HasFilter("field_key IS NOT NULL");
            step.Property(s => s.Type).HasMaxLength(16);
            step.Property(s => s.FieldKey).HasMaxLength(AdminQuizStep.FieldKeyMaxLength);
            step.Property(s => s.Title).HasMaxLength(AdminQuizStep.TitleMaxLength);
            step.Property(s => s.BackgroundImageUrl).HasMaxLength(AdminQuizStep.UrlMaxLength);
        });

        modelBuilder.Entity<AdminQuizSnapshot>(snapshot =>
        {
            snapshot.ToTable("quiz_snapshots");
            snapshot.HasKey(s => s.Id);
            snapshot.Property(s => s.Id).ValueGeneratedNever();
            snapshot.HasOne<AdminQuiz>().WithMany().HasForeignKey(s => s.QuizId).OnDelete(DeleteBehavior.Cascade);
            snapshot.HasIndex(s => new { s.QuizId, s.Version }).IsUnique();
            snapshot.Property(s => s.PublishedBy).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
        });

        modelBuilder.Entity<AdminQuizSession>(session =>
        {
            session.ToTable("quiz_sessions");
            session.HasKey(s => s.Id);
            session.Property(s => s.Id).ValueGeneratedNever();
            session.HasOne<AdminQuiz>().WithMany().HasForeignKey(s => s.QuizId).OnDelete(DeleteBehavior.Cascade);

            // A deleted quiz removes its snapshots and sessions together; no other delete of a snapshot is allowed.
            session.HasOne<AdminQuizSnapshot>().WithMany().HasForeignKey(s => s.SnapshotId).OnDelete(DeleteBehavior.NoAction);
            session.HasIndex(s => new { s.QuizId, s.ClientId }).IsUnique();
            session.HasIndex(s => s.SnapshotId);
        });
    }

    // ADR-0023: the challenge tables. The dialect adds the JSON store types, the JSON checks and the binary key collation.
    private static void ConfigureChallenges(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdminChallengeProgram>(program =>
        {
            program.ToTable("challenge_programs", t =>
            {
                t.HasCheckConstraint("ck_challenge_programs_state", $"state IN ('{AdminChallengeProgram.DraftState}', '{AdminChallengeProgram.PublishedState}')");
                t.HasCheckConstraint("ck_challenge_programs_published_version",
                    $"(state = '{AdminChallengeProgram.DraftState}' AND published_version IS NULL) OR (state = '{AdminChallengeProgram.PublishedState}' AND published_version IS NOT NULL)");
            });
            program.HasKey(p => p.Id);
            program.Property(p => p.Id).ValueGeneratedNever();
            program.HasIndex(p => p.Key).IsUnique();
            program.Property(p => p.Key).HasMaxLength(AdminChallengeProgram.KeyMaxLength);
            program.Property(p => p.Title).HasMaxLength(AdminChallengeProgram.TitleMaxLength);
            program.Property(p => p.DefaultLocale).HasMaxLength(AdminChallengeProgram.LocaleMaxLength);
            program.Property(p => p.State).HasMaxLength(16);
            program.Property(p => p.UpdatedBy).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
            program.Property(p => p.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<AdminChallengeDay>(day =>
        {
            day.ToTable("challenge_days");
            day.HasKey(d => d.Id);
            day.Property(d => d.Id).ValueGeneratedNever();
            day.HasOne<AdminChallengeProgram>().WithMany().HasForeignKey(d => d.ProgramId).OnDelete(DeleteBehavior.Cascade);
            day.HasIndex(d => new { d.ProgramId, d.Position }).IsUnique();
            day.Property(d => d.ArtKey).HasMaxLength(AdminChallengeDay.ArtKeyMaxLength);
        });

        modelBuilder.Entity<AdminChallengeSnapshot>(snapshot =>
        {
            snapshot.ToTable("challenge_snapshots");
            snapshot.HasKey(s => s.Id);
            snapshot.Property(s => s.Id).ValueGeneratedNever();
            snapshot.HasOne<AdminChallengeProgram>().WithMany().HasForeignKey(s => s.ProgramId).OnDelete(DeleteBehavior.Cascade);
            snapshot.HasIndex(s => new { s.ProgramId, s.Version }).IsUnique();
            snapshot.Property(s => s.PublishedBy).HasMaxLength(AdminAuditEntryRow.ActorMaxLength);
        });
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
        audit.Property(e => e.Via).HasMaxLength(AdminAuditEntryRow.ViaMaxLength);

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
