using System.Globalization;
using System.Security.Cryptography;
using AdminKit.Auth;
using AdminKit.Cli;
using AdminKit.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// A migrated database and a host (not started) with a fake clock and counting wrappers around the
/// password hasher and the TOTP verifier, for account and sign-in tests.
/// </summary>
internal sealed class AccountsHost : IDisposable
{
    public const string Password = "correct horse battery staple";

    private AccountsHost(IHost host, string database, FakeTimeProvider time)
    {
        Host = host;
        Database = database;
        Time = time;
    }

    public IHost Host { get; }

    public string Database { get; }

    public FakeTimeProvider Time { get; }

    public CountingPasswordHasher Hasher => Host.Services.GetRequiredService<CountingPasswordHasher>();

    public CountingTotpVerifier Totp => Host.Services.GetRequiredService<CountingTotpVerifier>();

    public AdminCredentialService Credentials => Host.Services.GetRequiredService<AdminCredentialService>();

    public static async Task<AccountsHost> CreateAsync(PostgresFixture postgres, Action<AdminKitOptions>? configure = null)
    {
        var database = await postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var host = AdminKitHosts.Build(
            o =>
            {
                o.UsePostgreSql(database);
                configure?.Invoke(o);
            },
            services =>
            {
                services.AddSingleton<TimeProvider>(time);
                services.AddSingleton<CountingPasswordHasher>();
                services.AddSingleton<IAdminPasswordHasher>(sp => sp.GetRequiredService<CountingPasswordHasher>());
                services.AddSingleton<CountingTotpVerifier>();
                services.AddSingleton<IAdminTotpVerifier>(sp => sp.GetRequiredService<CountingTotpVerifier>());
            });
        await host.Services.GetRequiredService<AdminKitMigrator>().MigrateAsync(null, CancellationToken.None);
        return new AccountsHost(host, database, time);
    }

    public Task<CommandResult> RunAsync(CliInput input, params string[] args) => AdminKitHosts.RunAsync(Host, input, ["admin-kit", .. args]);

    /// <summary>Creates an active admin through <c>create-superadmin</c> and returns its ID.</summary>
    public async Task<Guid> CreateAdminAsync(string email = "owner@example.com", string password = Password)
    {
        var result = await RunAsync(TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, password), "create-superadmin", "--email", email);
        Assert.True(result.ExitCode == 0, result.Error);
        return await ScalarAsync<Guid>($"SELECT id FROM admin.admins WHERE normalized_email = '{email.ToUpperInvariant()}'");
    }

    /// <summary>Gives the admin a live TOTP secret (encrypted as AdminKit stores it) and returns the plain secret.</summary>
    public async Task<byte[]> EnableTotpAsync(Guid adminId)
    {
        var secret = RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes);
        var protectedSecret = Host.Services.GetRequiredService<AdminTotpSecretProtector>().Protect(secret);
        await ExecuteAsync("UPDATE admin.admins SET totp_secret = @value, mfa_enabled = true WHERE id = @id", adminId, protectedSecret);
        return secret;
    }

    /// <summary>Stores a TOTP secret that this host's key ring cannot decrypt.</summary>
    public Task SetUnreadableTotpSecretAsync(Guid adminId)
    {
        var other = DataProtectionProvider.Create("another-application").CreateProtector(AdminTotpSecretProtector.Purpose);
        return ExecuteAsync("UPDATE admin.admins SET totp_secret = @value, mfa_enabled = true WHERE id = @id", adminId, other.Protect(RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes)));
    }

    /// <summary>Inserts a set of recovery codes and returns them as the admin sees them.</summary>
    public async Task<IReadOnlyList<string>> AddRecoveryCodesAsync(Guid adminId)
    {
        var codes = Enumerable.Range(0, AdminSecrets.RecoveryCodeCount).Select(_ => AdminSecrets.CreateRecoveryCode()).ToList();
        foreach (var code in codes)
        {
            await using var connection = await OpenAsync();
            await using var command = new NpgsqlCommand(
                "INSERT INTO admin.admin_recovery_codes (id, admin_id, code_hash, created_at) VALUES (gen_random_uuid(), @id, @hash, now())", connection);
            command.Parameters.AddWithValue("id", adminId);
            command.Parameters.AddWithValue("hash", AdminSecrets.HashRecoveryCode(AdminSecrets.NormalizeRecoveryCode(code)!));
            await command.ExecuteNonQueryAsync();
        }

        return codes;
    }

    /// <summary>Starts a pending sign-in as the password step does: stores the nonce hash and returns it.</summary>
    public async Task<byte[]> StartPendingSignInAsync(Guid adminId)
    {
        var (_, hash) = AdminSecrets.CreateToken();
        await ExecuteAsync("UPDATE admin.admins SET pending_sign_in_hash = @value, pending_sign_in_step = 'mfa' WHERE id = @id", adminId, hash);
        return hash;
    }

    public string CodeAt(byte[] secret, TimeSpan offset = default) =>
        AdminTotp.ComputeCode(secret, AdminTotp.GetTimeStep(Time.GetUtcNow() + offset)).ToString("D6", CultureInfo.InvariantCulture);

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public void Dispose() => Host.Dispose();

    private async Task ExecuteAsync(string sql, Guid adminId, byte[] value)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", adminId);
        command.Parameters.AddWithValue("value", value);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync();
        return connection;
    }
}

/// <summary>Counts hasher checks: with the stored hash (real) and with the dummy hash.</summary>
internal sealed class CountingPasswordHasher : IAdminPasswordHasher
{
    private readonly AdminPasswordHasher _inner = new();
    private int _real;
    private int _dummy;

    public int RealVerifies => Volatile.Read(ref _real);

    public int DummyVerifies => Volatile.Read(ref _dummy);

    public int AllVerifies => RealVerifies + DummyVerifies;

    public string Hash(string password) => _inner.Hash(password);

    public PasswordVerificationResult Verify(string? hash, string password)
    {
        Interlocked.Increment(ref hash is null ? ref _dummy : ref _real);
        return _inner.Verify(hash, password);
    }

    public void Reset()
    {
        Volatile.Write(ref _real, 0);
        Volatile.Write(ref _dummy, 0);
    }
}

/// <summary>Counts TOTP checks.</summary>
internal sealed class CountingTotpVerifier : IAdminTotpVerifier
{
    private readonly AdminTotp _inner = new();
    private int _count;

    public int Verifies => Volatile.Read(ref _count);

    public TotpMatch Verify(ReadOnlySpan<byte> secret, string code, long? lastAcceptedStep, DateTimeOffset now)
    {
        Interlocked.Increment(ref _count);
        return _inner.Verify(secret, code, lastAcceptedStep, now);
    }
}
