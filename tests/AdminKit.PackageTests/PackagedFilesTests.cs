using System.Net;
using Microsoft.Playwright;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>
/// The Files module in a host that uses the packed packages (not project references): the page, an upload
/// to the local store, the copied URL served by <c>UseAdminLocalFiles</c>, the style at 360 and 1280 pixels,
/// and the start with the S3 and Azure Blob registrations.
/// </summary>
public sealed class PackagedFilesTests(PackagedHost packages) : IClassFixture<PackagedHost>, IAsyncLifetime
{
    // A real 1 x 1 PNG, so that the browser can decode it.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "adminkit-package-files-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync() => _postgres.StartAsync();

    public async Task DisposeAsync()
    {
        await _postgres.DisposeAsync();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task The_packed_host_uploads_a_file_copies_its_url_and_serves_it_and_the_page_is_styled()
    {
        Assert.Equal(0, Microsoft.Playwright.Program.Main(["install", "chromium"]));
        var dir = await packages.BuildFilesHostAsync("files-local");
        var connection = _postgres.GetConnectionString();
        var passwordEnvironment = new Dictionary<string, string> { ["ADMINKIT_SUPERADMIN_PASSWORD"] = PackagedBrowser.Password };
        var migrate = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "migrate");
        Assert.True(migrate.ExitCode == 0, migrate.Output);
        var create = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "create-superadmin", "--email", "owner@example.com");
        Assert.True(create.ExitCode == 0, create.Output);

        var problems = await PackagedHost.RunHostAsync(dir, connection, new Dictionary<string, string> { ["Files__Root"] = _root }, async origin =>
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var context = await browser.NewContextAsync(new BrowserNewContextOptions { Permissions = ["clipboard-read", "clipboard-write"] });
            // Record each copied text in the page. The system clipboard is shared and can be read back empty.
            await context.AddInitScriptAsync("(() => { const write = navigator.clipboard.writeText.bind(navigator.clipboard); navigator.clipboard.writeText = async text => { await write(text); window.__adminkitCopied = text; }; })();");
            var page = await context.NewPageAsync();
            await PackagedBrowser.SignInAsync(page, origin);

            await page.GotoAsync(origin + "/admin/files");
            await page.Locator(".adminkit-files-empty").WaitForAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            var found = await PackagedBrowser.StyleProblemsAsync(page, "empty");

            await page.SetInputFilesAsync(".adminkit-dropzone-input", new FilePayload { Name = "Logo.PNG", MimeType = "image/png", Buffer = Png });
            await page.Locator(".adminkit-files-upload-row:has-text('Saved as logo.png')").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
            Assert.True(File.Exists(Path.Combine(_root, "logo.png")));
            found.AddRange(await PackagedBrowser.StyleProblemsAsync(page, "list"));

            await page.Locator(".adminkit-files-row:has-text('logo.png') .adminkit-files-copy-button").First.ClickAsync();
            var expected = origin + "/uploads/logo.png";
            // The copy runs after the click: wait for the recorded text.
            await page.WaitForFunctionAsync("expected => window.__adminkitCopied === expected", expected);
            var copied = await page.EvaluateAsync<string>("() => window.__adminkitCopied");
            Assert.Equal(expected, copied);

            using var http = new HttpClient();
            using var served = await http.GetAsync(new Uri(copied));
            Assert.Equal(HttpStatusCode.OK, served.StatusCode);
            Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
            Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal(Png, await served.Content.ReadAsByteArrayAsync());
            return found;
        });

        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    [Theory]
    [InlineData("s3")]
    [InlineData("azure")]
    public async Task The_packed_host_starts_with_the_cloud_store_registrations(string store)
    {
        var dir = await packages.BuildFilesHostAsync("files-" + store);

        var status = await PackagedHost.RunHostAsync(dir, _postgres.GetConnectionString(), new Dictionary<string, string> { ["Files__Store"] = store }, async origin =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var response = await http.GetAsync(new Uri(origin + "/admin/login"));
            return response.StatusCode;
        });

        Assert.Equal(HttpStatusCode.OK, status);
    }
}
