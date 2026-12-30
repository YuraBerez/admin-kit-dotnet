using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AdminKit.PackageTests;

/// <summary>
/// Packs AdminKit once, then builds hosts that reference the packed .nupkg (never a
/// ProjectReference) from a local feed and a clean NuGet cache.
/// </summary>
public sealed class PackagedHost : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "adminkit-package-test-" + Guid.NewGuid().ToString("N"));
    private string _version = string.Empty;

    /// <summary>The provider names of <see cref="BuildAsync"/>.</summary>
    public const string PostgreSql = "postgresql";

    /// <summary>SQL Server.</summary>
    public const string SqlServer = "sqlserver";

    /// <summary>SQLite.</summary>
    public const string Sqlite = "sqlite";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);

    // A version that no release has: package validation puts the released baseline in the same NuGet
    // cache, and the host must get the packages of this build.
    private static readonly string TestVersion = "99.0.0-packagetest." + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    private static readonly string[] Projects = ["AdminKit.Abstractions", "AdminKit", "AdminKit.PostgreSql", "AdminKit.SqlServer", "AdminKit.Sqlite", "AdminKit.Files", "AdminKit.Files.AzureBlob", "AdminKit.Files.S3", "AdminKit.FeatureFlags", "AdminKit.StoreBilling", "AdminKit.Quiz", "AdminKit.Identity", "AdminKit.Challenges", "AdminKit.Mcp"];

    private string Feed => Path.Combine(_work, "feed");

    private string PackagesCache => Path.Combine(_work, "packages");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Feed);
        // Pack a copy of the sources in the temp folder: it needs no earlier build, and its
        // restore, bin and obj never touch (or race) the other test assemblies.
        var copy = Path.Combine(_work, "source");
        var root = FindRepositoryRoot();
        foreach (var file in new[] { "Directory.Build.props", "Directory.Build.targets", "global.json", "README.md", ".editorconfig" })
        {
            Directory.CreateDirectory(copy);
            File.Copy(Path.Combine(root, file), Path.Combine(copy, file));
        }

        foreach (var project in Projects)
        {
            CopySource(Path.Combine(root, "src", project), Path.Combine(copy, "src", project));
        }

        foreach (var project in Projects)
        {
            var pack = await RunAsync(copy, "dotnet", ["pack", Path.Combine("src", project), "-c", "Release", "-nodeReuse:false", "--disable-build-servers", "-o", Feed, $"-p:Version={TestVersion}"]);
            Assert.True(pack.ExitCode == 0, pack.Output);
        }

        var nupkg = Path.GetFileName(Directory.GetFiles(Feed, "AdminKit.Abstractions.*.nupkg").Single());
        _version = nupkg["AdminKit.Abstractions.".Length..^".nupkg".Length];
    }

    public Task DisposeAsync()
    {
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: the temp folder is not part of the result.
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Builds a host that has no Razor components. <paramref name="projectBody"/> goes into its project
    /// file. The host references <c>AdminKit</c> and the package of <paramref name="provider"/>. The
    /// PostgreSQL <c>Program.cs</c> is the one of 0.4.0 (no <c>using AdminKit;</c>): its build is the test
    /// that a PostgreSQL host only adds a package (ADR-0012).
    /// </summary>
    public async Task<(string Dir, string BuildOutput)> BuildAsync(string name, string projectBody, string provider = PostgreSql)
    {
        var (package, method) = provider switch
        {
            PostgreSql => ("AdminKit.PostgreSql", "UsePostgreSql"),
            SqlServer => ("AdminKit.SqlServer", "UseSqlServer"),
            _ => ("AdminKit.Sqlite", "UseSqlite"),
        };
        var dir = Path.Combine(_work, name);
        Directory.CreateDirectory(dir);
        await WriteNuGetConfigAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                {projectBody}
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="AdminKit" Version="{_version}" />
                <PackageReference Include="{package}" Version="{_version}" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Program.cs"), """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddAdminKit(o =>
            {
                o.UsePostgreSql(builder.Configuration.GetConnectionString("AdminKit")!);
                o.TotpIssuer = "Example Admin";
                o.ApplyMigrationsOnStart = true;
                o.AllowUnpersistedDataProtectionKeys = true;
                o.ProductName = builder.Configuration["Brand:ProductName"] ?? "AdminKit";
                o.PrimaryColor = builder.Configuration["Brand:PrimaryColor"];
            });
            var app = builder.Build();
            app.MapAdminKit("/admin");
            app.Run();
            """.Replace("o.UsePostgreSql(", $"o.{method}(", StringComparison.Ordinal));

        var build = await RunAsync(dir, "dotnet", ["build", "-c", "Release", "-nodeReuse:false", "--disable-build-servers"]);
        Assert.True(build.ExitCode == 0, build.Output);
        return (dir, build.Output);
    }

    /// <summary>
    /// Builds a PostgreSQL host with the Files module from the packed packages. It references
    /// <c>AdminKit.Files</c>, <c>AdminKit.Files.AzureBlob</c> and <c>AdminKit.Files.S3</c>, so the build is the
    /// test that all three register. The setting <c>Files:Store</c> chooses the store at start: empty for the
    /// local directory <c>Files:Root</c>, or <c>s3</c> or <c>azure</c> with fake settings (no network at start).
    /// </summary>
    public async Task<string> BuildFilesHostAsync(string name)
    {
        var dir = Path.Combine(_work, name);
        Directory.CreateDirectory(dir);
        await WriteNuGetConfigAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="AdminKit" Version="{_version}" />
                <PackageReference Include="AdminKit.PostgreSql" Version="{_version}" />
                <PackageReference Include="AdminKit.Files" Version="{_version}" />
                <PackageReference Include="AdminKit.Files.AzureBlob" Version="{_version}" />
                <PackageReference Include="AdminKit.Files.S3" Version="{_version}" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Program.cs"), """
            using AdminKit;

            var builder = WebApplication.CreateBuilder(args);
            var origin = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://127.0.0.1:5000";
            var root = builder.Configuration["Files:Root"] ?? Path.Combine(Path.GetTempPath(), "example-files");
            var store = builder.Configuration["Files:Store"];
            var files = builder.Services.AddAdminKit(o =>
                {
                    o.UsePostgreSql(builder.Configuration.GetConnectionString("AdminKit")!);
                    o.TotpIssuer = "Example Admin";
                    o.ApplyMigrationsOnStart = true;
                    o.AllowUnpersistedDataProtectionKeys = true;
                })
                .AddFiles(o => o.PublicBaseUrl = origin + "/uploads");
            switch (store)
            {
                case "s3":
                    files.UseS3(o =>
                    {
                        o.Bucket = "example-media";
                        o.Region = "eu-west-1";
                        o.AccessKey = "example-access-key";
                        o.SecretKey = "example-secret-key";
                    });
                    break;
                case "azure":
                    files.UseAzureBlob(o =>
                    {
                        o.Container = "example-media";
                        o.ConnectionString = "UseDevelopmentStorage=true";
                    });
                    break;
                default:
                    files.UseLocalFileSystem(o => o.RootDirectory = root);
                    break;
            }

            var app = builder.Build();
            if (await app.RunAdminKitCommandsAsync(args))
            {
                return;
            }

            if (string.IsNullOrEmpty(store))
            {
                app.UseAdminLocalFiles("/uploads", root);
            }

            app.MapAdminKit("/admin");
            app.Run();
            """);
        var build = await RunAsync(dir, "dotnet", ["build", "-c", "Release", "-nodeReuse:false", "--disable-build-servers"]);
        Assert.True(build.ExitCode == 0, build.Output);
        return dir;
    }

    /// <summary>
    /// Builds a PostgreSQL host with the feature flags module from the packed packages: declared keys of
    /// three types, dynamic keys, <c>AddLiveOptions</c> and the open client endpoint <c>/remote-config</c>.
    /// </summary>
    public async Task<string> BuildFlagsHostAsync(string name)
    {
        var dir = Path.Combine(_work, name);
        Directory.CreateDirectory(dir);
        await WriteNuGetConfigAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="AdminKit" Version="{_version}" />
                <PackageReference Include="AdminKit.PostgreSql" Version="{_version}" />
                <PackageReference Include="AdminKit.FeatureFlags" Version="{_version}" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Program.cs"), """
            using AdminKit;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddOptions<CheckoutOptions>().BindConfiguration("Checkout");
            builder.Services.AddAdminKit(o =>
                {
                    o.UsePostgreSql(builder.Configuration.GetConnectionString("AdminKit")!);
                    o.TotpIssuer = "Example Admin";
                    o.ApplyMigrationsOnStart = true;
                    o.AllowUnpersistedDataProtectionKeys = true;
                })
                .AddFeatureFlags(builder.Configuration, f => f
                    .AddFlag("Checkout:NewFlow", d => { d.Description = "New checkout pages"; d.Group = "Checkout"; })
                    .AddString("Banner:Text", d => { d.Group = "Content"; d.MaxLength = 200; d.Default = "Welcome"; d.Public = true; })
                    .AddInteger("Checkout:MaxItems", d => { d.Group = "Checkout"; d.Min = 1; d.Max = 100; d.Default = 20; })
                    .AllowDynamicKeys()
                    .AddLiveOptions<CheckoutOptions>("Checkout"));

            var app = builder.Build();
            if (await app.RunAdminKitCommandsAsync(args))
            {
                return;
            }

            app.MapAdminKit("/admin");
            app.MapAdminKitRemoteConfig("/remote-config").AllowAnonymous();
            app.Run();

            sealed class CheckoutOptions
            {
                public int MaxItems { get; set; } = 20;
                public bool NewFlow { get; set; }
            }
            """);
        var build = await RunAsync(dir, "dotnet", ["build", "-c", "Release", "-nodeReuse:false", "--disable-build-servers"]);
        Assert.True(build.ExitCode == 0, build.Output);
        return dir;
    }

    /// <summary>
    /// Builds a PostgreSQL host with the billing, quiz, challenges and identity packages from the packed
    /// packages: the billing module (in-memory entitlements store) and the users list of one Identity user
    /// type <c>member</c> (one seeded member). One host serves all four page groups, so the
    /// tests pay for one build.
    /// </summary>
    public async Task<string> BuildModulesHostAsync(string name)
    {
        var dir = Path.Combine(_work, name);
        Directory.CreateDirectory(dir);
        await WriteNuGetConfigAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="AdminKit" Version="{_version}" />
                <PackageReference Include="AdminKit.PostgreSql" Version="{_version}" />
                <PackageReference Include="AdminKit.StoreBilling" Version="{_version}" />
                <PackageReference Include="AdminKit.Quiz" Version="{_version}" />
                <PackageReference Include="AdminKit.Identity" Version="{_version}" />
                <PackageReference Include="AdminKit.Challenges" Version="{_version}" />
                <PackageReference Include="AdminKit.Mcp" Version="{_version}" />
                <PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore" Version="10.0.16" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Program.cs"), """
            using AdminKit;
            using Microsoft.AspNetCore.Identity;
            using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Storage;
            using StoreBilling;
            using StoreBilling.Entitlements;

            var builder = WebApplication.CreateBuilder(args);
            var connection = builder.Configuration.GetConnectionString("AdminKit")!;
            builder.Services.AddDbContext<MemberDbContext>(o => o.UseNpgsql(connection));
            builder.Services.AddIdentityCore<IdentityUser>().AddEntityFrameworkStores<MemberDbContext>();
            builder.Services.AddStoreBilling().AddEntitlements(e => e
                .AddFeature("no_ads", "No ads")
                .AddEntitlement("premium", "no_ads")
                .MapProduct(Store.AppStore, "com.example.premium.monthly", "premium")
                .UseInMemoryStore());
            builder.Services.AddAdminKit(o =>
                {
                    o.UsePostgreSql(connection);
                    o.TotpIssuer = "Example Admin";
                    o.ApplyMigrationsOnStart = true;
                    o.AllowUnpersistedDataProtectionKeys = true;
                })
                .AddIdentityUsers<IdentityUser>("member", filter: u => true, configure: o => o.Type.DisplayName = "Members")
                .AddBilling(b => b.MapUserType("member"))
                .AddQuiz()
                .AddChallenges()
                .AddMcp();

            var app = builder.Build();
            if (await app.RunAdminKitCommandsAsync(args))
            {
                return;
            }

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<MemberDbContext>();
                await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA IF NOT EXISTS members;");
                var exists = await db.Database.SqlQueryRaw<string>("SELECT coalesce(to_regclass('members.\"AspNetUsers\"')::text, '') AS \"Value\"").SingleAsync();
                if (exists.Length == 0)
                {
                    await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
                }

                if (!await db.Users.AnyAsync())
                {
                    await scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>()
                        .CreateAsync(new IdentityUser { UserName = "jordan", Email = "jordan@example.com", EmailConfirmed = true });
                }
            }

            app.MapAdminKit("/admin");
            app.Run();

            sealed class MemberDbContext(DbContextOptions<MemberDbContext> options) : IdentityDbContext<IdentityUser>(options)
            {
                protected override void OnModelCreating(ModelBuilder builder)
                {
                    base.OnModelCreating(builder);
                    builder.HasDefaultSchema("members");
                }
            }
            """);
        var build = await RunAsync(dir, "dotnet", ["build", "-c", "Release", "-nodeReuse:false", "--disable-build-servers"]);
        Assert.True(build.ExitCode == 0, build.Output);
        return dir;
    }

    /// <summary>
    /// Builds a SQLite host with <c>AdminKit.Mcp</c> from the packed packages: one entity <c>orders</c> in its own
    /// SQLite database (setting <c>ConnectionStrings:Shop</c>), with a sensitive field, opted in for MCP updates, and
    /// three seeded rows. The MCP SDK is the exact <paramref name="mcpSdkVersion"/> (the version of the test client).
    /// </summary>
    public async Task<string> BuildMcpHostAsync(string name, string mcpSdkVersion)
    {
        var dir = Path.Combine(_work, name);
        Directory.CreateDirectory(dir);
        await WriteNuGetConfigAsync(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "Host.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="AdminKit" Version="{_version}" />
                <PackageReference Include="AdminKit.Sqlite" Version="{_version}" />
                <PackageReference Include="AdminKit.Mcp" Version="{_version}" />
                <PackageReference Include="ModelContextProtocol.AspNetCore" Version="[{mcpSdkVersion}]" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(dir, "Program.cs"), """
            using AdminKit;
            using AdminKit.Components;
            using Microsoft.EntityFrameworkCore;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddDbContext<ShopDb>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Shop")!));
            builder.Services.AddAdminKit(o =>
                {
                    o.UseSqlite(builder.Configuration.GetConnectionString("AdminKit")!);
                    o.TotpIssuer = "Example Admin";
                    o.ApplyMigrationsOnStart = true;
                    o.AllowUnpersistedDataProtectionKeys = true;
                })
                .AddEntity<ShopDb, Order>("orders", e =>
                {
                    e.DisplayName = "Orders";
                    e.Operations = AdminEntityOperations.Read | AdminEntityOperations.Update;
                    e.Title(o => o.Number);
                    e.Column(o => o.Number).Search().Sort();
                    e.Column(o => o.Note);
                    e.Column(o => o.Status).Filter()
                        .Chip("paid", AdminStatusTone.Success, "Paid")
                        .Chip("open", AdminStatusTone.Warning, "Open");
                    e.Column(o => o.Secret);
                    e.Sensitive(o => o.Secret);
                    e.Field(o => o.Number).MaxLength(40).Required();
                    e.Field(o => o.Note);
                    e.Field(o => o.Status).Option("open", "Open").Option("paid", "Paid");
                    e.Field(o => o.Secret);
                })
                .AddMcp(m => m.Entity("orders", e => e.AllowUpdate()));

            var app = builder.Build();
            if (await app.RunAdminKitCommandsAsync(args))
            {
                return;
            }

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
                await db.Database.EnsureCreatedAsync();
                if (!await db.Orders.AnyAsync())
                {
                    db.Orders.AddRange(
                        new Order { Id = 1, Number = "A-1", Note = "first", Status = "open", Secret = "secret-one", Version = 1 },
                        new Order { Id = 2, Number = "A-2", Note = "second", Status = "paid", Secret = "secret-two", Version = 1 },
                        new Order { Id = 3, Number = "A-3", Note = "third", Status = "open", Secret = "secret-three", Version = 1 });
                    await db.SaveChangesAsync();
                }
            }

            app.MapAdminKit("/admin");
            app.Run();

            sealed class Order
            {
                public int Id { get; set; }
                public string Number { get; set; } = string.Empty;
                public string? Note { get; set; }
                public string Status { get; set; } = "open";
                public string? Secret { get; set; }
                public long Version { get; set; }
            }

            sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
            {
                public DbSet<Order> Orders => Set<Order>();

                protected override void OnModelCreating(ModelBuilder modelBuilder) =>
                    modelBuilder.Entity<Order>().Property(o => o.Version).IsConcurrencyToken();
            }
            """);
        var build = await RunAsync(dir, "dotnet", ["build", "-c", "Release", "-nodeReuse:false", "--disable-build-servers"]);
        Assert.True(build.ExitCode == 0, build.Output);
        return dir;
    }

    /// <summary>Runs <c>admin-kit &lt;args&gt;</c> on the built host and returns the exit code and the output.</summary>
    public static async Task<(int ExitCode, string Output)> RunCommandAsync(string dir, string connectionString, IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", ["exec", Path.Combine(dir, "bin", "Release", "net10.0", "Host.dll"), "admin-kit", .. args])
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["ASPNETCORE_ENVIRONMENT"] = "Development", ["ConnectionStrings__AdminKit"] = connectionString },
        };
        foreach (var (key, value) in environment)
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(CommandTimeout);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output + await error);
    }

    /// <summary>Starts the built host and returns the status of <paramref name="path"/>.</summary>
    public static Task<HttpStatusCode> GetStatusAsync(string dir, string connectionString, string path) =>
        RunHostAsync(dir, connectionString, new Dictionary<string, string>(), async origin =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync(new Uri(origin + path));
            return response.StatusCode;
        });

    /// <summary>
    /// Starts the built host with the extra <paramref name="settings"/>, waits until it answers and
    /// runs <paramref name="use"/> with its origin (<c>http://127.0.0.1:port</c>).
    /// </summary>
    public static async Task<T> RunHostAsync<T>(string dir, string connectionString, IReadOnlyDictionary<string, string> settings, Func<string, Task<T>> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        await using var host = await StartHostAsync(dir, connectionString, settings);
        return await use(host.Origin);
    }

    /// <summary>
    /// Starts the built host with the extra <paramref name="settings"/> and waits until it answers. The caller
    /// stops it with <see cref="RunningHost.StopAsync"/> (a graceful stop, so the hosted services run their stop)
    /// or disposes it (the process is killed).
    /// </summary>
    public static async Task<RunningHost> StartHostAsync(string dir, string connectionString, IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var port = FreePort();
        var dll = Path.Combine(dir, "bin", "Release", "net10.0", "Host.dll");
        var start = new ProcessStartInfo("dotnet", ["exec", dll])
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}",
                ["ASPNETCORE_ENVIRONMENT"] = "Development",
                ["ConnectionStrings__AdminKit"] = connectionString,
            },
        };
        foreach (var (key, value) in settings)
        {
            start.Environment[key] = value;
        }

        var process = Process.Start(start)!;
        var log = new StringBuilder();
        process.OutputDataReceived += (_, e) => log.AppendLine(e.Data);
        process.ErrorDataReceived += (_, e) => log.AppendLine(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var host = new RunningHost(process, $"http://127.0.0.1:{port}", log);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline && !process.HasExited)
            {
                try
                {
                    using var response = await http.GetAsync(new Uri(host.Origin + "/admin/login"));
                    return host;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(500);
                }
            }

            throw new InvalidOperationException("The host did not answer. Log:" + Environment.NewLine + log);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private async Task WriteNuGetConfigAsync(string dir) =>
        await File.WriteAllTextAsync(Path.Combine(dir, "nuget.config"), $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{Feed}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="local"><package pattern="AdminKit*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);

    private async Task<(int ExitCode, string Output)> RunAsync(string workingDirectory, string file, string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(file, args)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["NUGET_PACKAGES"] = PackagesCache,
                ["DOTNET_NOLOGO"] = "true",
                ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "true",
            },
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"'{file} {string.Join(' ', args)}' ran longer than {CommandTimeout}.");
        }

        return (process.ExitCode, await output + await error);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void CopySource(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var dir in Directory.GetDirectories(from))
        {
            var name = Path.GetFileName(dir);
            if (name is not ("bin" or "obj"))
            {
                CopySource(dir, Path.Combine(to, name));
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AdminKit.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"AdminKit.slnx not found above {AppContext.BaseDirectory}."));
    }
}

/// <summary>A started packed host: its origin (<c>http://127.0.0.1:port</c>) and its output.</summary>
public sealed class RunningHost(Process process, string origin, StringBuilder log) : IAsyncDisposable
{
    public string Origin { get; } = origin;

    public string Log => log.ToString();

    /// <summary>Stops the host with SIGINT, as Ctrl+C does: the hosted services run their stop. Returns the exit code.</summary>
    public async Task<int> StopAsync()
    {
        using (var signal = Process.Start(new ProcessStartInfo("kill", ["-INT", process.Id.ToString(CultureInfo.InvariantCulture)])!))
        {
            await signal!.WaitForExitAsync();
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode;
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        await process.WaitForExitAsync();
        process.Dispose();
    }
}
