using System.Net;
using Microsoft.Playwright;
using Testcontainers.PostgreSql;

namespace AdminKit.PackageTests;

/// <summary>
/// A host with no Razor components of its own, built from the packed AdminKit .nupkg. The admin
/// shell loads <c>_framework/blazor.web.js</c>; without the file the interactive pages do not start.
/// </summary>
public sealed class PackagedHostTests : IClassFixture<PackagedHost>, IAsyncLifetime
{
    private const string ScriptPath = "/admin/_framework/blazor.web.js";

    private static readonly int[] Widths = [360, 1280];

    private readonly PackagedHost _host;
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public PackagedHostTests(PackagedHost host) => _host = host;

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task Host_with_RequiresAspNetWebAssets_serves_blazor_web_js()
    {
        var (dir, output) = await _host.BuildAsync("with-assets", "<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>");

        Assert.DoesNotContain("ADMINKIT001", output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await PackagedHost.GetStatusAsync(dir, _postgres.GetConnectionString(), ScriptPath));
    }

    [Fact]
    public async Task Host_without_RequiresAspNetWebAssets_gets_a_build_warning()
    {
        var (_, output) = await _host.BuildAsync("without-assets", string.Empty);

        Assert.Contains("warning ADMINKIT001", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminKitSuppressWebAssetsCheck_silences_the_warning()
    {
        var (_, output) = await _host.BuildAsync("suppressed", "<AdminKitSuppressWebAssetsCheck>true</AdminKitSuppressWebAssetsCheck>");

        Assert.DoesNotContain("ADMINKIT001", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PackagedHost.PostgreSql)]
    [InlineData(PackagedHost.SqlServer)]
    [InlineData(PackagedHost.Sqlite)]
    public async Task The_packaged_pages_have_their_styles_and_the_host_brand_colour(string provider)
    {
        Assert.Equal(0, Microsoft.Playwright.Program.Main(["install", "chromium"]));
        var (dir, _) = await _host.BuildAsync("styles-" + provider, "<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>", provider);
        await using var database = await PackagedDatabase.StartAsync(provider, _postgres);
        var settings = new Dictionary<string, string> { ["Brand__ProductName"] = "Acme Admin", ["Brand__PrimaryColor"] = "#0F766E" };

        var problems = await PackagedHost.RunHostAsync(dir, database.ConnectionString, settings, async origin =>
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
            var page = await browser.NewPageAsync();
            var found = new List<string>();
            foreach (var (path, script) in new[] { ("/admin/login", SignInProblems), ("/admin/no-such-page", ShellProblems) })
            {
                await page.GotoAsync(origin + path);
                foreach (var width in Widths)
                {
                    await page.SetViewportSizeAsync(width, 800);
                    found.AddRange((await page.EvaluateAsync<string[]>(script)).Select(p => $"{path} {width}px: {p}"));
                }
            }

            return found;
        });

        Assert.True(problems.Count == 0, string.Join(" | ", problems));
    }

    // The sign-in page: the stylesheet, the brand colour on the button, visible inputs, no overflow.
    private const string SignInProblems = """
        () => {
          const problems = [];
          if (![...document.styleSheets].some(s => /\/adminkit(\.\w+)?\.css$/.test((s.href || '').split('?')[0]))) problems.push('adminkit.css is not loaded');
          const button = document.querySelector('.adminkit-signin-card button');
          if (!button || getComputedStyle(button).backgroundColor !== 'rgb(15, 118, 110)') problems.push('button: ' + (button ? getComputedStyle(button).backgroundColor : 'none'));
          for (const input of document.querySelectorAll('.adminkit-signin-card input:not([type=hidden])')) {
            const s = getComputedStyle(input);
            if (parseFloat(s.borderTopWidth) < 1 || s.borderTopStyle === 'none') problems.push(input.id + ': no border');
          }
          if (document.querySelector('.adminkit-product')?.textContent.trim() !== 'Acme Admin') problems.push('no product name');
          if (document.documentElement.scrollWidth > document.documentElement.clientWidth) problems.push('horizontal overflow');
          return problems;
        }
        """;

    // The static 404 page in the shell: the theme with the brand colour and a surface app bar.
    private const string ShellProblems = """
        () => {
          const problems = [];
          const sheets = [...document.styleSheets].map(s => (s.href || '').split('?')[0]);
          if (!sheets.some(h => /\/adminkit(\.\w+)?\.css$/.test(h))) problems.push('adminkit.css is not loaded');
          if (!sheets.some(h => /\/MudBlazor\.min(\.\w+)?\.css$/.test(h))) problems.push('MudBlazor.min.css is not loaded');
          const primary = getComputedStyle(document.documentElement).getPropertyValue('--mud-palette-primary').trim();
          if (primary !== 'rgba(15,118,110,1)') problems.push('primary ' + primary);
          const bar = document.querySelector('.adminkit-appbar');
          if (!bar) return problems.concat('no app bar');
          const s = getComputedStyle(bar);
          if (s.backgroundColor !== 'rgb(255, 255, 255)') problems.push('app bar background ' + s.backgroundColor);
          if (parseFloat(s.borderBottomWidth) < 1) problems.push('app bar has no bottom border');
          if (bar.querySelector('.adminkit-product')?.textContent.trim() !== 'Acme Admin') problems.push('no product name');
          if (!document.querySelector('.adminkit-page-header h1')) problems.push('no page title');
          if (document.documentElement.scrollWidth > document.documentElement.clientWidth) problems.push('horizontal overflow');
          return problems;
        }
        """;
}
