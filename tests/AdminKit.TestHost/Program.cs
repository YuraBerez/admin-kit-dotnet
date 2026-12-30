using System.Globalization;
using System.Net;
using System.Security.Claims;
using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Hosting;
using AdminKit.Security;
using AdminKit.TestHost.Components;
using AdminKit.TestModule;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using StoreBilling;
using StoreBilling.Entitlements;
using StoreBilling.Entitlements.EntityFrameworkCore;

namespace AdminKit.TestHost;

/// <summary>
/// The host of the integration tests. Settings: <c>ConnectionStrings:AdminKit</c> (runtime),
/// <c>ConnectionStrings:AdminKitMigrations</c>, <c>AdminKit:ApplyMigrationsOnStart</c>,
/// <c>AdminKit:MigrationsGrantTo</c>, <c>AdminKit:Prefix</c>, <c>AdminKit:TestModule</c> (adds the
/// module <c>TestAdminModule</c>), <c>AdminKit:SampleModule</c> (adds the sample module with its UI kit page), <c>AdminKit:UserStores</c> (adds the user types <c>customer</c> and
/// <c>partner</c> over the seeded <c>FakeUserData</c>; <c>AdminKit:UserStoreTimeoutSeconds</c> sets the
/// customer store timeout), <c>AdminKit:Billing</c> (the billing module with the user type <c>customer</c>
/// mapped: <c>true</c> with the in-memory StoreBilling store and its editable catalog, <c>ef</c> with the
/// EF Core store over <see cref="TestBillingDbContext"/> (the test creates its tables), <c>in-code</c>
/// with only the in-code catalog, <c>module-only</c> without StoreBilling), <c>AdminKit:Entities</c>
/// (the entities <c>product</c> and <c>ledger_entry</c> of <see cref="TestShop"/>; the host creates and
/// seeds their tables in the schema <c>app</c>; <c>AdminKit:EntityDelaySeconds</c> delays every ledger
/// query and <c>AdminKit:EntityTimeoutSeconds</c> sets the ledger timeout), <c>Jwt:Key</c> (base64),
/// <c>AdminKit:HealthChecks</c> (health checks of the host, which are registered without a check by default; healthy, degraded, unhealthy with an exception that must
/// not show, and a slow one), <c>AdminKit:NoHealthChecks</c> (no health checks at all),
/// <c>AdminKit:Quiz</c> and <c>AdminKit:Challenges</c> (the quiz and the challenges module), <c>AdminKit:Mcp</c> (the MCP module with its token section on the sessions pages),
/// <c>AdminKit:FeatureFlags</c> (the feature flags module with three bool flags, one with a very long key, a
/// public string, an integer and a public JSON key, and dynamic keys with the prefix <c>RemoteConfig</c>; the
/// client endpoint at <c>/remote-config</c> and, without authorization, at <c>/remote-config-open</c>; the
/// sources of the test host come last, so <c>LaterSources</c> is <c>Warn</c>),
/// <c>AdminKit:CodeRoles:&lt;name&gt;</c> (a code role with comma-separated permissions),
/// <c>AdminKit:AllowUnpersistedDataProtectionKeys</c>, <c>AdminKit:SkipAuditStartCheck</c> (a host
/// without a database), <c>PersistKeys</c> (default true),
/// <c>AdminKit:RequireHost</c> and <c>AdminKit:AllowNetworks</c> (comma-separated),
/// <c>AdminKit:StoreKeysInAdminSchema</c>, <c>HostHsts</c> (<c>UseHsts</c> before the map),
/// <c>HostHeaders</c> (a host header middleware that overwrites CSP, <c>X-Frame-Options</c> and
/// <c>Cache-Control</c> in its own <c>OnStarting</c>),
/// <c>ForwardedHeaders</c> (<c>trust-all</c> or <c>proxy:&lt;address&gt;</c>) and
/// <c>Scenario</c>, which selects the host pipeline (see <see cref="Scenarios"/>).
/// </summary>
public sealed class Program
{
    /// <summary>The issuer and audience of the test JWTs.</summary>
    public const string JwtIssuer = "test-issuer";

    /// <summary>The remote IP of every request (the test server has none).</summary>
    public static readonly IPAddress TestRemoteIp = IPAddress.Parse("192.0.2.10");

    /// <summary>A request header that sets the remote IP of the request.</summary>
    public const string TestRemoteIpHeader = "X-Test-Remote-Ip";

    /// <summary>
    /// <c>plain</c>; <c>fallback</c> (catch-all and fallback file); <c>jwt</c> (JWT default, JWT-only
    /// default policy that needs a <c>sub</c> claim, fallback policy, explicit auth calls after the map); <c>jwt-single</c> (one JWT scheme, no default);
    /// <c>jwt-implicit</c> (like <c>jwt</c> without explicit auth calls, plus a catch-all);
    /// <c>pathbase</c> (<c>UsePathBase("/app")</c>); <c>auth-before</c> (<c>UseAuthorization</c> before the
    /// map); <c>blazor</c> (own Blazor app at the root); <c>blazor-identity</c> (plus Identity cookies
    /// and a revalidating provider); <c>localized</c> (host <c>ResourcesPath = "Translations"</c>, request
    /// culture <c>uk</c>); <c>map-twice</c>; <c>identity-users</c> (like <c>plain</c>, plus the user
    /// types <c>customer</c> and <c>partner</c> over ASP.NET Core Identity, see <see cref="HostIdentityTokens"/>).
    /// </summary>
    public static readonly IReadOnlySet<string> Scenarios = new HashSet<string>(StringComparer.Ordinal)
    {
        "plain", "fallback", "jwt", "jwt-single", "jwt-implicit", "pathbase", "auth-before", "blazor", "blazor-identity", "localized", "map-twice", "identity-users",
    };

    private const string CountSettingsSql = "SELECT count(*) FROM admin.settings";

    private Program()
    {
    }

    /// <summary>Entry point: runs an <c>admin-kit</c> command or the web host.</summary>
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // The tests run in the environment "Testing": map the static web assets of the build output,
        // as Development does.
        builder.WebHost.UseStaticWebAssets();
        var configuration = builder.Configuration;
        var services = builder.Services;

        var scenario = configuration["Scenario"] ?? "plain";
        if (!Scenarios.Contains(scenario))
        {
            throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }

        var adminKit = services.AddAdminKit(o =>
        {
            if (configuration.GetConnectionString("AdminKit") is { } connectionString)
            {
                o.UsePostgreSql(connectionString);
            }

            o.MigrationsConnectionString = configuration.GetConnectionString("AdminKitMigrations");
            o.ApplyMigrationsOnStart = configuration.GetValue<bool>("AdminKit:ApplyMigrationsOnStart");
            o.MigrationsGrantTo = configuration["AdminKit:MigrationsGrantTo"];
            o.TotpIssuer = "AdminKit Test";
            o.AllowUnpersistedDataProtectionKeys = configuration.GetValue<bool>("AdminKit:AllowUnpersistedDataProtectionKeys");
            foreach (var role in configuration.GetSection("AdminKit:CodeRoles").GetChildren())
            {
                o.AddRole(role.Key, role.Value?.Split(',') ?? []);
            }

            // Sign-in and session options of a test, for example AdminKit:Options:Session:IdleTimeout.
            configuration.GetSection("AdminKit:Options").Bind(o);

            // Hardening: comma-separated lists.
            if (configuration["AdminKit:RequireHost"] is { Length: > 0 } hosts)
            {
                o.RequireHost(hosts.Split(','));
            }

            if (configuration["AdminKit:AllowNetworks"] is { Length: > 0 } networks)
            {
                o.AllowNetworks(networks.Split(','));
            }

            if (configuration.GetValue<bool>("AdminKit:StoreKeysInAdminSchema"))
            {
                o.StoreDataProtectionKeysInAdminSchema();
            }
        });
        services.AddSingleton(new AdminKitTestEndpoints(MapProbes));

        // Pipeline tests have no database: their hosts skip the audit start check.
        if (configuration.GetValue<bool>("AdminKit:SkipAuditStartCheck"))
        {
            services.Replace(ServiceDescriptor.Singleton<IAdminAuditStartCheck, NoAuditStartCheck>());
        }
        if (configuration.GetValue<bool>("AdminKit:TestModule"))
        {
            adminKit.AddModule<TestAdminModule>();
        }

        // The host registers health checks (none, so the health widget shows an empty state) unless a test turns them off.
        if (!configuration.GetValue<bool>("AdminKit:NoHealthChecks"))
        {
            var checks = services.AddHealthChecks();
            if (configuration.GetValue<bool>("AdminKit:HealthChecks"))
            {
                checks
                    .AddCheck("database", () => HealthCheckResult.Healthy("Connected"))
                    .AddCheck("cache", () => HealthCheckResult.Degraded("Slow answers"))
                    .AddCheck("mail", () => HealthCheckResult.Unhealthy("No answer", new InvalidOperationException("secret connection detail")))
                    .AddAsyncCheck("slow", async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2));
                        return HealthCheckResult.Healthy("Finished late");
                    });
            }
        }

        if (configuration.GetValue<bool>("AdminKit:SampleModule"))
        {
            adminKit.AddModule<AdminKit.Sample.Orders.SampleModule>();
        }

        if (configuration.GetValue<bool>("AdminKit:UserStores"))
        {
            services.AddSingleton(FakeUserData.Seeded());
            adminKit
                .AddUserStore<FakeUserStore>("customer", t =>
                {
                    t.DisplayName = "Customers";
                    t.StoreTimeout = TimeSpan.FromSeconds(configuration.GetValue("AdminKit:UserStoreTimeoutSeconds", 30));
                    foreach (var field in FakeUserTypes.CustomerFields)
                    {
                        t.Fields.Add(field);
                    }
                })
                .AddUserStore<ReadOnlyUserStore>("partner", t => t.DisplayName = "Partners");
        }

        var entities = configuration.GetValue<bool>("AdminKit:Entities");
        if (entities)
        {
            TestShop.Add(services, adminKit, configuration);
        }

        if (configuration.GetValue<bool>("AdminKit:FeatureFlags"))
        {
            adminKit.AddFeatureFlags(builder.Configuration, f =>
            {
                f.LaterSources = AdminFeatureFlagLaterSources.Warn;
                f.AddFlag("Checkout:NewFlow", d => { d.Description = "New checkout pages for every customer of the test shop"; d.Group = "Checkout"; });
                f.AddFlag("Search:Suggestions", d => { d.Default = true; d.Group = "Checkout"; });
                f.AddFlag("Experiments:AVeryLongSegmentNameThatKeepsGoingForTheOverflowCheck:AnotherVeryLongSegmentNameWithoutAnyBreak:Enabled", d => d.Description = "A key and a description with no break opportunity: Thisisaverylongwordwithoutanyspacesatalltoseethatthelayoutwraps");
                f.AddString("Banner:Text", d => { d.Description = "The banner of the home page"; d.Group = "Content"; d.MaxLength = 200; d.Public = true; d.Default = "Welcome"; });
                f.AddInteger("Search:PageSize", d => { d.Group = "Content"; d.Min = 10; d.Max = 100; d.Default = 20; });
                f.AddJson("Home:Sections", d => { d.Group = "Content"; d.MaxBytes = 4096; d.Public = true; });
                f.Requires("Checkout:NewFlow", "Search:Suggestions");
                f.AllowDynamicKeys(d => d.MaxKeys = 5);
            });
        }

        if (configuration.GetValue<bool>("AdminKit:Quiz"))
        {
            adminKit.AddQuiz();
        }

        if (configuration.GetValue<bool>("AdminKit:Challenges"))
        {
            adminKit.AddChallenges(o => o.Locales.Add("uk"));
        }

        if (configuration.GetValue<bool>("AdminKit:Mcp"))
        {
            adminKit.AddMcp();
        }

        var filesRoot = configuration["AdminKit:Files"];
        if (!string.IsNullOrEmpty(filesRoot))
        {
            adminKit
                .AddFiles(o =>
                {
                    o.PublicBaseUrl = configuration["AdminKit:FilesPublicBaseUrl"] ?? "http://localhost/uploads";
                    o.MaxFileSize = configuration.GetValue("AdminKit:FilesMaxMegabytes", 25) * 1024L * 1024;
                })
                .UseLocalFileSystem(o => o.RootDirectory = filesRoot);
        }

        if (configuration["AdminKit:Billing"] is { Length: > 0 } billing && billing != "false")
        {
            // The tab of a mapped user type needs a registered user type (V17), so the mapping comes with the user stores.
            var userStores = configuration.GetValue<bool>("AdminKit:UserStores");
            adminKit.AddBilling(b =>
            {
                if (userStores)
                {
                    b.MapUserType("customer");
                }

                if (billing != "module-only")
                {
                    b.UseDeadLetters<TestDeadLetterStore>();
                }
            });
            if (billing != "module-only")
            {
                services.AddStoreBilling().AddEntitlements(e =>
                {
                    e.AddFeature("no_ads", "No ads").AddFeature("offline_maps")
                        .AddEntitlement("premium", "no_ads", "offline_maps")
                        .MapProduct(Store.AppStore, "com.example.premium.monthly", "premium")
                        .MapProduct(new ProductRef { Store = Store.GooglePlay, ProductId = "premium", PlanId = "yearly" }, "premium");
                    if (billing == "in-code")
                    {
                        e.Services.AddSingleton<IEntitlementStore, InMemoryEntitlementStore>();
                    }
                    else if (billing == "ef")
                    {
                        services.AddDbContext<TestBillingDbContext>(o => o.UseNpgsql(configuration.GetConnectionString("AdminKit")));
                        e.UsePostgreSqlStore<TestBillingDbContext>();
                        if (configuration["AdminKit:BillingTables"] == "background")
                        {
                            services.AddHostedService<TestBillingTablesInBackground>();
                        }
                        else if (configuration.GetValue("AdminKit:BillingTables", true))
                        {
                            services.AddHostedService<TestBillingTables>();
                        }
                    }
                    else
                    {
                        e.UseInMemoryStore();
                    }
                });
            }
        }

        switch (scenario)
        {
            case "jwt" or "jwt-implicit":
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => ConfigureJwt(o, configuration));
                services.AddAuthorizationBuilder()
                    .SetDefaultPolicy(new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser().RequireClaim("sub").Build())
                    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                break;
            case "jwt-single":
                services.AddAuthentication().AddJwtBearer(o => ConfigureJwt(o, configuration));
                break;
            case "blazor":
                services.AddRazorComponents().AddInteractiveServerComponents();
                break;
            case "blazor-identity":
                services.AddRazorComponents().AddInteractiveServerComponents();
                services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
                services.AddCascadingAuthenticationState();
                services.AddScoped<AuthenticationStateProvider, HostRevalidatingProvider>();
                break;
            case "localized":
                services.AddLocalization(o => o.ResourcesPath = "Translations");
                break;
            case "identity-users":
                HostIdentityTokens.Add(services, adminKit, configuration.GetConnectionString("AdminKit")
                    ?? throw new InvalidOperationException("The scenario identity-users needs ConnectionStrings:AdminKit."));
                break;
        }

        // A persisted key ring, as AdminKit requires outside Development. Tests of the key check
        // turn it off with PersistKeys = false.
        if (configuration.GetValue("PersistKeys", true))
        {
            services.AddDataProtection().PersistKeysToFileSystem(
                new DirectoryInfo(Path.Combine(Path.GetTempPath(), "adminkit-testhost-keys")));
        }

        // ForwardedHeaders: "trust-all" (every source) or "proxy:<address>" (one known proxy).
        var forwarded = configuration["ForwardedHeaders"];
        if (!string.IsNullOrEmpty(forwarded))
        {
            services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
                o.KnownProxies.Clear();
                o.KnownIPNetworks.Clear();
                if (forwarded.StartsWith("proxy:", StringComparison.Ordinal))
                {
                    o.KnownProxies.Add(IPAddress.Parse(forwarded["proxy:".Length..]));
                }
            });
        }

        var app = builder.Build();
        if (await app.RunAdminKitCommandsAsync(args))
        {
            return;
        }

        if (entities)
        {
            await TestShop.InitializeAsync(app.Services);
        }

        app.Use((context, next) =>
        {
            // A test can act as another client address (the rate limit is per address).
            if (context.Request.Headers.TryGetValue(TestRemoteIpHeader, out var ip) && IPAddress.TryParse(ip, out var address))
            {
                context.Connection.RemoteIpAddress = address;
            }

            context.Connection.RemoteIpAddress ??= TestRemoteIp;
            return next(context);
        });

        if (!string.IsNullOrEmpty(forwarded))
        {
            app.UseForwardedHeaders();
        }

        if (configuration.GetValue<bool>("HostHsts"))
        {
            app.UseHsts();
        }

        // A host security-header middleware before the map that writes in its own OnStarting
        // callback, which runs after the admin callback.
        if (configuration.GetValue<bool>("HostHeaders"))
        {
            app.Use((context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    headers.ContentSecurityPolicy = "default-src *";
                    headers.Remove("X-Frame-Options");
                    headers.XFrameOptions = "SAMEORIGIN";
                    headers.CacheControl = "public, max-age=600";
                    headers["X-Host-Header"] = "set";
                    return Task.CompletedTask;
                });
                return next(context);
            });
        }

        if (scenario == "localized")
        {
            app.UseRequestLocalization(o => o.SetDefaultCulture("uk").AddSupportedCultures("uk").AddSupportedUICultures("uk"));
            app.MapGet("/test/culture", () => Results.Text(CultureInfo.CurrentUICulture.Name)).AllowAnonymous();
        }

        if (scenario == "pathbase")
        {
            app.UsePathBase("/app");
            app.UseRouting();
        }

        if (scenario == "auth-before")
        {
            app.UseAuthorization();
        }

        if (!string.IsNullOrEmpty(filesRoot))
        {
            app.UseAdminLocalFiles("/uploads", filesRoot);
        }

        app.MapAdminKit(configuration["AdminKit:Prefix"] ?? "/admin");

        if (scenario == "map-twice")
        {
            app.MapAdminKit("/other-admin");
        }

        if (scenario is "jwt" or "pathbase")
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        if (configuration.GetValue<bool>("AdminKit:FeatureFlags"))
        {
            // The client endpoint of the feature flags: the host policy by default, and an opt-out for the test.
            app.MapAdminKitRemoteConfig("/remote-config");
            app.MapAdminKitRemoteConfig("/remote-config-open").AllowAnonymous();
        }

        // Reads admin.settings with the runtime connection: shows that the tables exist and that
        // the runtime role may read them.
        app.MapGet("/test/settings-count", async (IConfiguration config, CancellationToken cancellationToken) =>
        {
            await using var connection = new NpgsqlConnection(config.GetConnectionString("AdminKit"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(CountSettingsSql, connection);
            return Results.Ok(await command.ExecuteScalarAsync(cancellationToken));
        }).AllowAnonymous();

        // The host user of a request outside the admin; empty when there is none.
        app.MapGet("/test/host-user", (ClaimsPrincipal user) => Results.Text(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty))
            .AllowAnonymous();

        // A host endpoint with the default policy and no scheme of its own: its challenge is the host's default.
        app.MapGet("/test/host-authorized", (ClaimsPrincipal user) => Results.Text(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty))
            .RequireAuthorization();

        if (scenario.StartsWith("jwt", StringComparison.Ordinal))
        {
            app.MapGet("/api/me", (ClaimsPrincipal user) => Results.Ok(user.FindFirstValue("sub"))).RequireAuthorization();
        }

        if (scenario is "fallback" or "jwt-implicit")
        {
            app.MapGet("/{**slug}", () => Results.Text("host catch-all"));
        }

        if (scenario == "fallback")
        {
            app.MapFallbackToFile("index.html");
        }

        if (scenario.StartsWith("blazor", StringComparison.Ordinal))
        {
            app.UseAntiforgery();
            app.MapStaticAssets();
            app.MapRazorComponents<HostApp>().AddInteractiveServerRenderMode();
        }

        await app.RunAsync();
    }

    private static void ConfigureJwt(JwtBearerOptions options, ConfigurationManager configuration)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = JwtIssuer,
            ValidAudience = JwtIssuer,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(
                configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not set."))),
        };
    }

    // Probe endpoints inside the admin branch.
    private static void MapProbes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/test/context", (IAdminContext context) => Results.Json(new
        {
            id = context.Actor.Id,
            displayName = context.Actor.DisplayName,
            kind = context.Actor.Kind.ToString(),
            remoteIp = context.RemoteIp?.ToString(),
            mfa = context.IsMfaSession,
            correlationId = context.CorrelationId,
        })).AllowAnonymous().ExcludeFromDescription();

        endpoints.MapGet("/test/sign-in", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "admin-1"), new Claim(ClaimTypes.Name, "Test Admin")],
                AdminKitAuthentication.Scheme);
            await context.SignInAsync(AdminKitAuthentication.Scheme, new ClaimsPrincipal(identity));
            return Results.Ok();
        }).AllowAnonymous().ExcludeFromDescription();
    }
}

/// <summary>The audit start check of a host without a database: checks nothing.</summary>
internal sealed class NoAuditStartCheck : IAdminAuditStartCheck
{
    public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
