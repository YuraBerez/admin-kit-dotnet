using System.Net;
using System.Net.Sockets;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace AdminKit.IntegrationTests.Files;

/// <summary>
/// The Files module in a real host and browser (Chromium): the upload through the circuit, the
/// public URL served by <c>UseAdminLocalFiles</c> with its headers, the audit entries, the CSP
/// that lets the preview image load, and the style of the page at 360 and 1280 pixels.
/// </summary>
public sealed class FilesHostTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    // A real 1 x 1 PNG, so that the browser can decode it.
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly Lazy<int> Install = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "adminkit-files-it-" + Guid.NewGuid().ToString("N"));

    // Returns the style problems of the page; an empty list is a pass.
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
          const zone = document.querySelector('.adminkit-dropzone');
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

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task An_upload_through_the_circuit_is_served_audited_and_previewed_and_the_page_is_styled()
    {
        Assert.Equal(0, Install.Value);
        var port = FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:Files"] = _root, ["AdminKit:FilesPublicBaseUrl"] = origin + "/uploads" },
            kestrel: true,
            kestrelPort: port);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var violations = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(message.Text);
            }
        };
        await SignInAsync(page, origin, host, secret);

        var response = await page.GotoAsync(origin + "/admin/files");
        await page.Locator(".adminkit-files-empty").WaitForAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var csp = (await response!.AllHeadersAsync())["content-security-policy"];
        Assert.Contains($"img-src 'self' data: {origin};", csp, StringComparison.Ordinal);
        await AssertStyledAsync(page, "empty");

        // The browser says text/html; the module ignores it and stores image/png.
        await page.SetInputFilesAsync(".adminkit-dropzone-input", new FilePayload { Name = "My Logo.PNG", MimeType = "text/html", Buffer = Png });
        try
        {
            await page.Locator(".adminkit-files-upload-row:has-text('Saved as my-logo.png')").WaitForAsync(new LocatorWaitForOptions { Timeout = 15000 });
        }
        catch (TimeoutException)
        {
            var body = await page.Locator(".adminkit-page").InnerTextAsync();
            throw new Xunit.Sdk.XunitException("The upload did not finish. Page text: " + body + " | Logs: " + string.Join(" / ", host.Factory.Log.Entries.Where(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning).TakeLast(10).Select(e => e.Message).Concat(host.Factory.Log.Exceptions.TakeLast(3))));
        }
        await page.Locator("img.adminkit-files-thumb").WaitForAsync();
        await page.WaitForFunctionAsync("() => { const i = document.querySelector('img.adminkit-files-thumb'); return i && i.complete && i.naturalWidth > 0; }");
        Assert.Empty(violations);
        Assert.True(File.Exists(Path.Combine(_root, "my-logo.png")));
        await AssertStyledAsync(page, "list");

        using var http = new HttpClient();
        using var served = await http.GetAsync(origin + "/uploads/my-logo.png");
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", served.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("public, max-age=86400", served.Headers.CacheControl!.ToString());
        Assert.Equal(Png, await served.Content.ReadAsByteArrayAsync());

        // A second upload of the same name gets a new name; the first file stays.
        await page.SetInputFilesAsync(".adminkit-dropzone-input", new FilePayload { Name = "my-logo.png", MimeType = "image/png", Buffer = Png });
        await page.Locator(".adminkit-files-upload-row:has-text('Saved as my-logo-2.png')").WaitForAsync();

        // HTML named as an image is refused and writes nothing.
        await page.SetInputFilesAsync(".adminkit-dropzone-input", new FilePayload { Name = "evil.png", MimeType = "image/png", Buffer = "<script>alert(1)</script>"u8.ToArray() });
        await page.Locator(".adminkit-files-upload-row:has-text('does not match')").WaitForAsync();
        Assert.False(File.Exists(Path.Combine(_root, "evil.png")));

        // Delete with a confirmation.
        await page.Locator(".adminkit-files-row:has-text('my-logo-2.png') .adminkit-files-delete-button").ClickAsync();
        await page.Locator(".adminkit-files-delete").WaitForAsync();
        await AssertStyledAsync(page, "delete");
        await page.ClickAsync(".adminkit-files-delete-confirm");
        await page.Locator(".adminkit-files-row:has-text('my-logo-2.png')").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        Assert.False(File.Exists(Path.Combine(_root, "my-logo-2.png")));

        // A folder, then a file in it.
        await page.ClickAsync("button:has-text('New folder')");
        await page.FillAsync(".adminkit-files-folder-name input", "Team Photos");
        await page.ClickAsync(".adminkit-form-actions .adminkit-button-primary");
        await page.Locator(".adminkit-files-folder-link:has-text('team-photos')").WaitForAsync();
        Assert.True(Directory.Exists(Path.Combine(_root, "team-photos")));

        var audit = await host.ScalarAsync<string>(
            "SELECT string_agg(action || ':' || outcome || ':' || coalesce(target_id, ''), ',' ORDER BY occurred_at, id) FROM admin.audit_entries WHERE action LIKE 'files.%'");
        Assert.Contains("files.upload:attempted:", audit, StringComparison.Ordinal);
        Assert.Contains("files.upload:succeeded:my-logo.png", audit, StringComparison.Ordinal);
        Assert.Contains("files.upload:succeeded:my-logo-2.png", audit, StringComparison.Ordinal);
        Assert.Contains("files.delete:succeeded:my-logo-2.png", audit, StringComparison.Ordinal);
        Assert.Contains("files.folder.create:succeeded:team-photos", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", audit, StringComparison.Ordinal);
    }

    // The spike of the plan (section 5.5): the default hub options carry the default limit of 25 MB.
    [Theory]
    [InlineData(25)]
    [InlineData(100)]
    public async Task A_file_of_the_size_limit_goes_through_the_circuit_with_the_default_hub_options(int megabytes)
    {
        Assert.Equal(0, Install.Value);
        var port = FreePort();
        var origin = "http://localhost:" + port;
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:Files"] = _root, ["AdminKit:FilesPublicBaseUrl"] = origin + "/uploads", ["AdminKit:FilesMaxMegabytes"] = megabytes.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            kestrel: true,
            kestrelPort: port);
        var secret = await host.EnableTotpAsync(await host.CreateAdminAsync());
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        await SignInAsync(page, origin, host, secret);
        await page.GotoAsync(origin + "/admin/files");
        await page.Locator(".adminkit-files-empty").WaitForAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        var source = Path.Combine(Path.GetTempPath(), "adminkit-files-big-" + Guid.NewGuid().ToString("N"), "big.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, Enumerable.Repeat((byte)'a', megabytes * 1024 * 1024).ToArray());

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await page.SetInputFilesAsync(".adminkit-dropzone-input", source);
        await page.Locator(".adminkit-files-upload-row:has-text('Saved as big.txt')").WaitForAsync(new LocatorWaitForOptions { Timeout = 240000 });
        watch.Stop();

        Directory.Delete(Path.GetDirectoryName(source)!, recursive: true);
        Assert.Equal(megabytes * 1024L * 1024, new FileInfo(Path.Combine(_root, "big.txt")).Length);
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(4), $"{megabytes} MB took {watch.Elapsed}.");
    }

    [Fact]
    public async Task The_local_file_server_is_public_safe_and_hides_everything_else()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".tmp"));
        await File.WriteAllBytesAsync(Path.Combine(_root, ".tmp", "partial"), Png);
        await File.WriteAllBytesAsync(Path.Combine(_root, "notes.txt"), "hello"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(_root, "page.html"), "<script>alert(1)</script>"u8.ToArray());
        await File.WriteAllBytesAsync(Path.Combine(_root, "image.svg"), "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray());
        Directory.CreateDirectory(Path.Combine(_root, "folder"));
        var outside = Path.Combine(Path.GetTempPath(), "adminkit-files-it-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.json"), "{\"key\":\"secret\"}");
        File.CreateSymbolicLink(Path.Combine(_root, "x.json"), Path.Combine(outside, "secret.json"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "linked"), outside);
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:Files"] = _root });
        using var client = host.Factory.CreateClient();

        using var text = await client.GetAsync("/uploads/notes.txt");

        Assert.Equal(HttpStatusCode.OK, text.StatusCode);
        Assert.Equal("text/plain", text.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", text.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", text.Headers.GetValues("X-Content-Type-Options").Single());
        foreach (var path in new[] { "/uploads/.tmp/partial", "/uploads/page.html", "/uploads/image.svg", "/uploads/folder", "/uploads/folder/", "/uploads/", "/uploads/%2e%2e/appsettings.json", "/uploads/..%2f..%2fetc/passwd", "/uploads/.hidden", "/uploads/x.json", "/uploads/linked/secret.json" })
        {
            using var response = await client.GetAsync(path);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, $"{path}: {(int)response.StatusCode}");
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Directory.Delete(outside, recursive: true);
    }

    [Fact]
    public async Task The_files_page_is_not_open_without_the_admin_cookie()
    {
        await using var host = await SignInHost.CreateAsync(
            postgres,
            extra: new Dictionary<string, string?> { ["AdminKit:Files"] = _root });
        using var client = host.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/admin/files");

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("adminkit-files", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static async Task SignInAsync(IPage page, string origin, SignInHost host, byte[] secret)
    {
        await page.GotoAsync(origin + "/admin/login");
        await page.FillAsync("#adminkit-email", "owner@example.com");
        await page.FillAsync("#adminkit-password", SignInHost.Password);
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync("**/admin/login/mfa**");
        await page.FillAsync("#adminkit-code", host.Code(secret));
        await page.ClickAsync("button[type=submit]");
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/admin/");
    }

    private static async Task AssertStyledAsync(IPage page, string state)
    {
        var problems = new List<string>();
        foreach (var width in new[] { 360, 1280 })
        {
            await page.SetViewportSizeAsync(width, 800);
            await page.WaitForTimeoutAsync(500);
            var found = await page.EvaluateAsync<string[]>(StyleProblems);
            problems.AddRange(found.Select(p => $"{width}px: {p}"));
        }

        Assert.True(problems.Count == 0, $"{state}: {string.Join(" | ", problems)}");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
