using System.Net;
using System.Security.Cryptography;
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
    private const string Password = "correct horse battery staple";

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
        var passwordEnvironment = new Dictionary<string, string> { ["ADMINKIT_SUPERADMIN_PASSWORD"] = Password };
        var migrate = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "migrate");
        Assert.True(migrate.ExitCode == 0, migrate.Output);
        var create = await PackagedHost.RunCommandAsync(dir, connection, passwordEnvironment, "create-superadmin", "--email", "owner@example.com");
        Assert.True(create.ExitCode == 0, create.Output);

        var problems = await PackagedHost.RunHostAsync(dir, connection, new Dictionary<string, string> { ["Files__Root"] = _root }, async origin =>
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var context = await browser.NewContextAsync(new BrowserNewContextOptions { Permissions = ["clipboard-read", "clipboard-write"] });
            var page = await context.NewPageAsync();
            await SignInAsync(page, origin);

            await page.GotoAsync(origin + "/admin/files");
            await page.Locator(".adminkit-files-empty").WaitForAsync();
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            var found = await StyleProblemsAsync(page, "empty");

            await page.SetInputFilesAsync(".adminkit-files-input", new FilePayload { Name = "Logo.PNG", MimeType = "image/png", Buffer = Png });
            await page.Locator(".adminkit-files-upload-row:has-text('Saved as logo.png')").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
            Assert.True(File.Exists(Path.Combine(_root, "logo.png")));
            found.AddRange(await StyleProblemsAsync(page, "list"));

            await page.Locator(".adminkit-files-row:has-text('logo.png') .adminkit-files-copy-button").First.ClickAsync();
            var expected = origin + "/uploads/logo.png";
            // The copy runs after the click, and a read can be refused for a moment: retry until the URL is there.
            await page.WaitForFunctionAsync("async expected => { try { return (await navigator.clipboard.readText()) === expected; } catch { return false; } }", expected);
            var copied = await page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
            Assert.Equal(origin + "/uploads/logo.png", copied);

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

    // The first sign-in enrolls the authenticator: the page shows the key, and the code of that key confirms it.
    private static async Task SignInAsync(IPage page, string origin)
    {
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/enroll**");
        var key = (await page.Locator(".adminkit-totp-key").InnerTextAsync()).Replace(" ", string.Empty, StringComparison.Ordinal);
        await page.FillAsync("#adminkit-code", TotpCode(key));
        await page.ClickAsync("button[type=submit]");
        await page.Locator("a[href='/admin/']").First.WaitForAsync();
    }

    // RFC 6238: HMAC-SHA1, 6 digits, 30-second steps. The key is the Base32 text of the enrollment page.
    private static string TotpCode(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        var buffer = 0;
        var bits = 0;
        foreach (var c in base32.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(char.ToUpperInvariant(c), StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }

        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        var counter = new byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, bytes.ToArray());
        hmac.AppendData(counter);
        var hash = hmac.GetHashAndReset();
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> StyleProblemsAsync(IPage page, string state)
    {
        var found = new List<string>();
        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.WaitForTimeoutAsync(500);
            found.AddRange((await page.EvaluateAsync<string[]>(StyleProblems)).Select(p => $"{state} {width}px: {p}"));
        }

        return found;
    }

    private const string StyleProblems = """
        () => {
          const problems = [];
          const transparent = c => c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c);
          const sheets = [...document.styleSheets].map(s => (s.href || '').split('?')[0]);
          if (!sheets.some(h => /\/adminkit(\.\w+)?\.css$/.test(h))) problems.push('adminkit.css is not loaded');
          if (!sheets.some(h => /\/MudBlazor\.min(\.\w+)?\.css$/.test(h))) problems.push('MudBlazor.min.css is not loaded');
          const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility === 'visible'; };
          const background = el => { let e = el; while (e) { const c = getComputedStyle(e).backgroundColor; if (!transparent(c)) return c; e = e.parentElement; } return 'rgb(255, 255, 255)'; };
          const buttons = [...document.querySelectorAll('.adminkit-page .mud-button-root:not(.mud-icon-button)')].filter(visible);
          for (const button of buttons) {
            const s = getComputedStyle(button);
            const border = parseFloat(s.borderTopWidth) >= 1 && s.borderTopStyle !== 'none' && !transparent(s.borderTopColor) && s.borderTopColor !== background(button.parentElement);
            const fill = !transparent(s.backgroundColor) && s.backgroundColor !== background(button.parentElement);
            const text = s.color !== background(button.parentElement);
            if (!border && !fill && !text) problems.push('button "' + button.textContent.trim() + '": no border, background or contrast');
          }
          const zone = document.querySelector('.adminkit-files-dropzone');
          if (zone) {
            const z = getComputedStyle(zone);
            if (parseFloat(z.borderTopWidth) < 1 || z.borderTopStyle === 'none') problems.push('the drop zone has no border');
            const input = zone.querySelector('input[type=file]');
            if (!input || input.getBoundingClientRect().width < zone.clientWidth - 1 || input.getBoundingClientRect().height < zone.clientHeight - 1) problems.push('the file input does not cover the drop zone');
          }
          const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
          if (overflow > 0) {
            const wide = [...document.body.querySelectorAll('*')].filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth + 1).pop();
            problems.push('horizontal overflow of ' + overflow + ' px (' + (wide ? wide.tagName.toLowerCase() + '.' + [...wide.classList].join('.') : '?') + ')');
          }
          return problems;
        }
        """;
}
