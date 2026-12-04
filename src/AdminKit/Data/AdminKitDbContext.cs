using Microsoft.EntityFrameworkCore;

namespace AdminKit.Data;

/// <summary>The AdminKit tables in schema <c>admin</c>. Create it with <see cref="AdminDbContextFactory"/>.</summary>
internal sealed class AdminKitDbContext(DbContextOptions<AdminKitDbContext> options) : DbContext(options)
{
    internal const string Schema = "admin";
    internal const string MigrationsHistoryTable = "__migrations_history";

    public DbSet<AdminSetting> Settings => Set<AdminSetting>();

    public DbSet<AdminAccount> Admins => Set<AdminAccount>();

    public DbSet<AdminRecoveryCode> RecoveryCodes => Set<AdminRecoveryCode>();

    public DbSet<AdminInvitation> Invitations => Set<AdminInvitation>();

    public DbSet<AdminToken> Tokens => Set<AdminToken>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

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
            key.Property(k => k.Id).UseIdentityAlwaysColumn();
        });
    }
}
