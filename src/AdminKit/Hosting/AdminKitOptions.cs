using AdminKit.Authorization;
using AdminKit.Data;

namespace AdminKit;

/// <summary>Options of AdminKit. Set them in <c>services.AddAdminKit(o =&gt; ...)</c>.</summary>
public sealed class AdminKitOptions
{
    private readonly List<AdminCodeRole> _codeRoles = [];

    /// <summary>The runtime connection string, set by the options method of a provider package (<c>UsePostgreSql</c>, <c>UseSqlServer</c>, <c>UseSqlite</c>).</summary>
    internal string? ConnectionString { get; private set; }

    /// <summary>The database dialect, set with <see cref="ConnectionString"/>.</summary>
    internal AdminDbDialect? Dialect { get; private set; }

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

    /// <summary>
    /// The product name in the header of the sign-in pages, in the app bar of the admin and in the
    /// browser tab title, for example <c>"Acme Admin"</c>. The default is <c>"AdminKit"</c>.
    /// </summary>
    public string ProductName { get; set; } = "AdminKit";

    /// <summary>
    /// An optional logo next to <see cref="ProductName"/> in the sign-in header and the app bar,
    /// shown 32 pixels high. Use a root path of a file that the host serves, for example
    /// <c>"/brand/logo.svg"</c>, or a <c>data:image/...</c> URL. The admin CSP loads images only from
    /// the same origin and <c>data:</c>, so a URL on another origin stops the start. The default is
    /// null: no logo.
    /// </summary>
    public string? LogoUrl { get; set; }

    /// <summary>
    /// The brand colour of the admin as <c>#RRGGBB</c>, for example <c>"#0F766E"</c>: primary
    /// buttons, links, the selected menu entry and focus rings, in the shell and on the sign-in
    /// pages. AdminKit makes the dark-mode variant itself, and makes a colour with too little
    /// contrast darker (light mode) or lighter (dark mode). Another format stops the start. The
    /// default is null: the AdminKit indigo (<c>#4F46E5</c>).
    /// </summary>
    public string? PrimaryColor { get; set; }

    /// <summary>
    /// Shows the light, dark and automatic theme switch in the app bar and under the sign-in card. The
    /// choice is kept in the browser of the admin. Without a choice (automatic) the theme follows the
    /// system setting <c>prefers-color-scheme</c>. Set <c>false</c> to hide the switch: the theme then
    /// always follows the system setting. The default is <c>true</c>.
    /// </summary>
    public bool ShowThemeSwitch { get; set; } = true;

    /// <summary>Session lifetimes.</summary>
    public AdminSessionOptions Session { get; } = new();

    /// <summary>Lockout and the sign-in rate limit.</summary>
    public AdminSignInOptions SignIn { get; } = new();

    /// <summary>The password rules.</summary>
    public AdminPasswordOptions Password { get; } = new();

    /// <summary>Lifetimes of invitation and password reset links.</summary>
    public AdminInvitationOptions Invitations { get; } = new();

    /// <summary>The dashboard: time zone, cache time and the settings of each widget.</summary>
    public AdminDashboardOptions Dashboard { get; } = new();

    /// <summary>The cache: an opt-in distributed cache for the widget results and the admin names.</summary>
    public AdminCacheOptions Cache { get; } = new();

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

    /// <summary>
    /// Sends <c>Strict-Transport-Security: max-age=31536000</c> on HTTPS responses of the admin,
    /// without <c>includeSubDomains</c> and <c>preload</c>. Never on <c>localhost</c>,
    /// <c>127.0.0.1</c> or <c>::1</c>, and never in place of a header that the host already set (for
    /// example with <c>UseHsts</c>). The default is true.
    /// </summary>
    public bool Hsts { get; set; } = true;

    /// <summary>The host names of <see cref="RequireHost"/>.</summary>
    internal List<string> Hosts { get; } = [];

    /// <summary>The networks of <see cref="AllowNetworks"/>, as given.</summary>
    internal List<string> Networks { get; } = [];

    /// <summary>True after <see cref="StoreDataProtectionKeysInAdminSchema"/>.</summary>
    internal bool StoreKeysInAdminSchema { get; private set; }

    /// <summary>
    /// Sets the database. Called by the options method of a provider package. A second call with
    /// another provider throws.
    /// </summary>
    internal AdminKitOptions UseDatabase(AdminDbDialect dialect, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (Dialect is not null && Dialect.GetType() != dialect.GetType())
        {
            throw new InvalidOperationException(
                $"AdminKit already uses {Dialect.Name} ({Dialect.OptionsMethod}). Call only one of o.UsePostgreSql, o.UseSqlServer or o.UseSqlite.");
        }

        Dialect = dialect;
        ConnectionString = connectionString;
        return this;
    }

    /// <summary>
    /// Serves the admin only for these host names: a request with another <c>Host</c> gets 404
    /// before authentication. A name matches on every port; <c>name:port</c> matches one port and
    /// <c>name:*</c> every port; <c>*.example.com</c> matches every subdomain. Many calls add names.
    /// The <c>Host</c> header comes from the client, so this is not access control on its own when
    /// clients can reach the application without the proxy that routes by host name.
    /// </summary>
    /// <param name="hosts">Host names, for example <c>"admin.example.com"</c>.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="hosts"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="hosts"/> is empty.</exception>
    public AdminKitOptions RequireHost(params string[] hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        if (hosts.Length == 0)
        {
            throw new ArgumentException("Give at least one host name.", nameof(hosts));
        }

        Hosts.AddRange(hosts);
        return this;
    }

    /// <summary>
    /// Serves the admin only for client addresses in these networks: a request from another address
    /// gets 404 before authentication. The address is <c>HttpContext.Connection.RemoteIpAddress</c>;
    /// behind a proxy, call <c>UseForwardedHeaders</c> before <c>MapAdminKit</c> and trust only the
    /// own proxies (<c>KnownProxies</c>, <c>KnownIPNetworks</c>), else a client can fake its address.
    /// An IPv4 address mapped to IPv6 is checked as IPv4. Many calls add networks. A network that is
    /// not valid stops the start.
    /// </summary>
    /// <param name="cidrs">Networks in CIDR notation, for example <c>"10.0.0.0/8"</c> or <c>"2001:db8::/32"</c>.</param>
    /// <returns>These options.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cidrs"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="cidrs"/> is empty.</exception>
    public AdminKitOptions AllowNetworks(params string[] cidrs)
    {
        ArgumentNullException.ThrowIfNull(cidrs);
        if (cidrs.Length == 0)
        {
            throw new ArgumentException("Give at least one network.", nameof(cidrs));
        }

        Networks.AddRange(cidrs);
        return this;
    }

    /// <summary>
    /// Stores the application's Data Protection key ring in the table
    /// <c>admin.data_protection_keys</c>. The host's own cookies and antiforgery tokens use the same
    /// key ring. The keys then sit in the same database as the data they protect, so also protect
    /// them at rest with a key outside the database (for example <c>ProtectKeysWithCertificate</c>
    /// or a key management service); without it, AdminKit logs a warning on start. Do not call
    /// <c>PersistKeysTo...</c> too: two key repositories stop the start.
    /// </summary>
    /// <returns>These options.</returns>
    public AdminKitOptions StoreDataProtectionKeysInAdminSchema()
    {
        StoreKeysInAdminSchema = true;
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
