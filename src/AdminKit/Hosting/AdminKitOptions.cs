using AdminKit.Authorization;

namespace AdminKit;

/// <summary>Options of AdminKit. Set them in <c>services.AddAdminKit(o =&gt; ...)</c>.</summary>
public sealed class AdminKitOptions
{
    private readonly List<AdminCodeRole> _codeRoles = [];

    /// <summary>The runtime connection string, set by <see cref="UseNpgsql"/>.</summary>
    internal string? ConnectionString { get; private set; }

    /// <summary>
    /// The connection string for migrations, for a separate migration role that owns schema
    /// <c>admin</c>. When it is null, migrations use the runtime connection string.
    /// </summary>
    public string? MigrationsConnectionString { get; set; }

    /// <summary>
    /// Applies the AdminKit migrations when the host starts, before it accepts requests. A failed
    /// migration stops the start. The default is false: run <c>admin-kit migrate</c> instead.
    /// </summary>
    public bool ApplyMigrationsOnStart { get; set; }

    /// <summary>
    /// The runtime role that gets the data rights on schema <c>admin</c> after a migration on
    /// start. Use it only with <see cref="MigrationsConnectionString"/>. The command line uses
    /// <c>admin-kit migrate --grant-to &lt;role&gt;</c> instead.
    /// </summary>
    public string? MigrationsGrantTo { get; set; }

    /// <summary>
    /// Who must use MFA. The default is <see cref="AdminMfaPolicy.Required"/>: every admin enrolls
    /// TOTP at the first sign-in.
    /// </summary>
    public AdminMfaPolicy Mfa { get; set; } = AdminMfaPolicy.Required;

    /// <summary>
    /// The issuer name that authenticator apps show next to the account, for example
    /// <c>"Example Admin"</c>. Required. There is no default from the host name, so a test issuer
    /// never reaches a real application.
    /// </summary>
    public string? TotpIssuer { get; set; }

    /// <summary>Session lifetimes.</summary>
    public AdminSessionOptions Session { get; } = new();

    /// <summary>Lockout and the sign-in rate limit.</summary>
    public AdminSignInOptions SignIn { get; } = new();

    /// <summary>The password rules.</summary>
    public AdminPasswordOptions Password { get; } = new();

    /// <summary>Lifetimes of invitation and password reset links.</summary>
    public AdminInvitationOptions Invitations { get; } = new();

    /// <summary>The audit log: retention.</summary>
    public AdminAuditOptions Audit { get; } = new();

    /// <summary>
    /// Lets the host start outside Development when AdminKit cannot see a persisted Data Protection
    /// key ring (a warning instead of a start failure). Set it only when the keys are persisted in
    /// a way that AdminKit cannot detect, for example an IIS app pool with a loaded user profile or
    /// a mounted key directory. Without persisted keys, TOTP secrets and admin cookies do not
    /// survive a restart. The default is false.
    /// </summary>
    public bool AllowUnpersistedDataProtectionKeys { get; set; }

    /// <summary>Sets the PostgreSQL connection string that AdminKit uses at run time. Required.</summary>
    /// <param name="connectionString">An Npgsql connection string to the host's database.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is null, empty or white space.</exception>
    public AdminKitOptions UseNpgsql(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConnectionString = connectionString;
        return this;
    }

    /// <summary>The roles declared with <see cref="AddRole"/>, in the order of the calls.</summary>
    internal IReadOnlyList<AdminCodeRole> CodeRoles => _codeRoles;

    /// <summary>
    /// Declares a role from code. AdminKit creates or updates it in the database on sync (after
    /// <c>admin-kit migrate</c>, after <see cref="ApplyMigrationsOnStart"/>, or else at the first
    /// permission check of the process). It is read-only in the UI and can be assigned to admins.
    /// When a role is no longer declared, it keeps its assignments but gives no permissions. A
    /// custom role with the same name wins: the code role is not applied and an error is logged.
    /// </summary>
    /// <param name="name">The role name: 1 to 64 characters, unique without case, not a built-in role name.</param>
    /// <param name="permissions">Registered permission names. Permissions for SuperAdmin only are not allowed.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="permissions"/> is null.</exception>
    /// <remarks>The name and the permissions are checked when the host starts; a problem stops the start.</remarks>
    public AdminKitOptions AddRole(string name, params string[] permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        _codeRoles.Add(new AdminCodeRole(name, [.. permissions]));
        return this;
    }
}
