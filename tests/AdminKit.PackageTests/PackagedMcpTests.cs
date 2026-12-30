using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Playwright;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AdminKit.PackageTests;

/// <summary>
/// ADR-0024 (Verification): a real MCP client over Streamable HTTP against a Kestrel host that is built from the
/// packed packages (not project references). The token comes from the token service (the create dialog of the
/// sessions page); the client sends no cookie. The audit log is read after a graceful stop of the host, which
/// writes the aggregated read entries of the current minute (no wait for the minute to close).
/// </summary>
public sealed class PackagedMcpTests(PackagedHost packages) : IClassFixture<PackagedHost>
{
    private const string Endpoint = "/admin/adminkit_mcp";
    private const string Reason = "end-to-end test";

    [Fact]
    public async Task A_packed_host_serves_a_real_mcp_client_with_a_token_reads_masks_writes_and_audits()
    {
        Assert.Equal(0, Microsoft.Playwright.Program.Main(["install", "chromium"]));
        var dir = await packages.BuildMcpHostAsync("mcp", SdkVersion());
        var folder = Directory.CreateTempSubdirectory("adminkit-package-mcp-").FullName;
        try
        {
            var adminDb = Path.Combine(folder, "admin.db");
            var connection = new SqliteConnectionStringBuilder { DataSource = adminDb }.ToString();
            var settings = new Dictionary<string, string>
            {
                ["ConnectionStrings__Shop"] = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "shop.db") }.ToString(),
                ["ADMINKIT_SUPERADMIN_PASSWORD"] = PackagedBrowser.Password,
            };
            var migrate = await PackagedHost.RunCommandAsync(dir, connection, settings, "migrate");
            Assert.True(migrate.ExitCode == 0, migrate.Output);
            var create = await PackagedHost.RunCommandAsync(dir, connection, settings, "create-superadmin", "--email", "owner@example.com");
            Assert.True(create.ExitCode == 0, create.Output);

            await using var host = await PackagedHost.StartHostAsync(dir, connection, settings);
            var token = await IssueWriteTokenAsync(host.Origin);

            await UseClientAsync(host.Origin, token);

            Assert.Equal(0, await host.StopAsync());
            AssertAudit(adminDb);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    // The loaded client is the leg's SDK version; the host gets exactly that version.
    private static string SdkVersion()
    {
        var version = typeof(McpClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        return version.Split('+')[0];
    }

    // The token service is internal: a host issues a token through the create dialog of the sessions page.
    private static async Task<string> IssueWriteTokenAsync(string origin)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        var page = await browser.NewPageAsync();
        var (step, key) = await PackagedBrowser.SignInAsync(page, origin);
        await CheckSelectAndChipAsync(page, origin);
        await page.GotoAsync(origin + "/admin/profile/sessions");
        await page.Locator("[data-mcp-section=own] [data-mcp-action=create]").WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await page.ClickAsync("[data-mcp-action=create]");
        await page.Locator(".adminkit-mcp-create input[data-mcp-field=name]").FillAsync("End-to-end agent");
        await page.Locator(".adminkit-mcp-create [data-mcp-field=read-only] input[type=checkbox], .adminkit-mcp-create input[type=checkbox][data-mcp-field=read-only]").First.UncheckAsync();

        // The dialog with its code field, from the packed package: styles load, no horizontal scroll at 360 and 1280 px.
        var problems = await PackagedBrowser.StyleProblemsAsync(page, "token dialog");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        Assert.Equal("one-time-code", await page.Locator(".adminkit-mcp-create input[data-mcp-field=proof]").GetAttributeAsync("autocomplete"));

        // The issue needs a fresh code: the sign-in used the current step, so wait for the next one.
        await page.Locator(".adminkit-mcp-create input[data-mcp-field=proof]").FillAsync(await PackagedBrowser.NextCodeAsync(key, step));
        await page.ClickAsync("[data-mcp-action=submit]");
        var field = page.Locator(".adminkit-mcp-create [data-mcp-token] input, .adminkit-mcp-create input[data-mcp-token]").First;
        await field.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
        var token = await field.InputValueAsync();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token;
    }

    // The status-chip column on the list and the detail page, and the select field on the edit form, from the packed package.
    private static async Task CheckSelectAndChipAsync(IPage page, string origin)
    {
        var problems = new List<string>();
        foreach (var (path, ready, script) in new[]
        {
            ("/admin/entities/orders", ".adminkit-entity-chip .mud-chip", ChipProblems),
            ("/admin/entities/orders/details?id=2", ".adminkit-entity-chip .mud-chip", ChipProblems),
            ("/admin/entities/orders/edit?id=1", ".adminkit-entity-select", SelectProblems),
        })
        {
            await page.GotoAsync(origin + path);
            await page.Locator(ready).First.WaitForAsync(new LocatorWaitForOptions { Timeout = 30000 });
            problems.AddRange(await PackagedBrowser.StyleProblemsAsync(page, path, script));
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private const string ChipProblems = """
        () => {
          const problems = [];
          const chips = [...document.querySelectorAll('.adminkit-entity-chip .mud-chip')];
          if (chips.length === 0) problems.push('no status chip');
          for (const chip of chips) {
            const c = getComputedStyle(chip).backgroundColor;
            if (c === 'transparent' || /rgba\(.*,\s*0\)$/.test(c)) problems.push('chip "' + chip.textContent.trim() + '": no background');
          }
          if (!chips.some(c => c.textContent.includes('Paid') || c.textContent.includes('Open'))) problems.push('no chip label');
          return problems;
        }
        """;

    private const string SelectProblems = """
        () => {
          const problems = [];
          const border = document.querySelector('.adminkit-entity-select .mud-input-outlined-border');
          if (!border) return ['no select'];
          const s = getComputedStyle(border);
          if (parseFloat(s.borderTopWidth) < 1 || s.borderTopStyle === 'none') problems.push('the select has no border');
          const select = document.querySelector('.adminkit-entity-select');
          if (!select.textContent.includes('Open') && ![...select.querySelectorAll('input')].some(i => i.value.includes('Open'))) problems.push('the select does not show the option label');
          return problems;
        }
        """;

    private static async Task UseClientAsync(string origin, string token)
    {
        // No cookie: the handler keeps none, and the only credential is the bearer token.
        using var handler = new HttpClientHandler { UseCookies = false };
        using var http = new HttpClient(handler);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(origin + Endpoint) }, http, ownsHttpClient: false);
        await using var client = await McpClient.CreateAsync(transport);

        var tools = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.Contains("search_rows", tools);
        Assert.Contains("get_row", tools);
        Assert.Contains("update_row", tools);

        var search = await DataAsync(client, "search_rows", new() { ["entity"] = "orders" });
        Assert.Equal(["1", "2", "3"], search.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).Order().ToList());

        var row = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        Assert.Equal("***", row.GetProperty("values").GetProperty("secret").GetString());
        Assert.Equal("open", row.GetProperty("values").GetProperty("status").GetString());
        Assert.DoesNotContain("secret-one", row.GetRawText(), StringComparison.Ordinal);
        var version = row.GetProperty("version").GetString()!;

        var preview = await DataAsync(client, "update_row", UpdateArguments(version, confirm: false));
        Assert.Equal("preview", preview.GetProperty("status").GetString());
        var unchanged = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        Assert.Equal("first", unchanged.GetProperty("values").GetProperty("note").GetString());

        var commit = await DataAsync(client, "update_row", UpdateArguments(version, confirm: true));
        Assert.Equal("succeeded", commit.GetProperty("status").GetString());
        var changed = await DataAsync(client, "get_row", new() { ["entity"] = "orders", ["id"] = "1" });
        Assert.Equal("changed by the agent", changed.GetProperty("values").GetProperty("note").GetString());
    }

    private static Dictionary<string, object?> UpdateArguments(string version, bool confirm) =>
        new() { ["entity"] = "orders", ["id"] = "1", ["changes"] = new Dictionary<string, object?> { ["note"] = "changed by the agent" }, ["version"] = version, ["reason"] = Reason, ["confirm"] = confirm };

    private static async Task<JsonElement> DataAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var result = await client.CallToolAsync(tool, arguments);
        var json = result.StructuredContent ?? JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text).RootElement;
        Assert.False(result.IsError ?? false, json.GetRawText());
        return json.GetProperty("data");
    }

    private static void AssertAudit(string adminDb)
    {
        var entries = ReadAudit(adminDb);

        // The write: the service entries of the update carry via = mcp and the reason; the call entry is the tool's.
        var writes = entries.Where(e => e.Action == "entities.orders.update").ToList();
        Assert.NotEmpty(writes);
        Assert.All(writes, e => Assert.Equal("mcp", e.Via));
        Assert.Contains(writes, e => e.Outcome == "succeeded" && e.TargetId == "1" && e.Reason == Reason);
        Assert.Contains(entries, e => e.Action == "adminkit_mcp.tool.call" && e.TargetId == "update_row");

        // The reads: one aggregated entry for each tool with the IDs of the rows, never their values.
        var reads = entries.Where(e => e.Action == "adminkit_mcp.tool.read").ToList();
        // A call that spans a UTC minute boundary writes one entry per minute, so collect all entries of each tool.
        var searches = reads.Where(e => e.TargetId == "search_rows").ToList();
        Assert.NotEmpty(searches);
        Assert.Equal(["1", "2", "3"], searches.SelectMany(e => RowIds(e)).Distinct().Order().ToList());
        var gets = reads.Where(e => e.TargetId == "get_row").ToList();
        Assert.NotEmpty(gets);
        Assert.Equal(["1"], gets.SelectMany(e => RowIds(e)).Distinct().ToList());
        Assert.DoesNotContain(entries, e => (e.After ?? string.Empty).Contains("secret-one", StringComparison.Ordinal));
    }

    private static List<string> RowIds(AuditRow entry)
    {
        using var after = JsonDocument.Parse(entry.After!);
        return [.. after.RootElement.GetProperty("row_ids").EnumerateArray().Select(i => i.GetString()!)];
    }

    private static List<AuditRow> ReadAudit(string adminDb)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = adminDb, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();
        using var table = connection.CreateCommand();
        table.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%audit_entries'";
        var name = (string)table.ExecuteScalar()!;
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT action, target_id, outcome, via, reason, after FROM \"{name}\" ORDER BY id";
        using var reader = command.ExecuteReader();
        var rows = new List<AuditRow>();
        while (reader.Read())
        {
            rows.Add(new AuditRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return rows;
    }

    private sealed record AuditRow(string Action, string? TargetId, string Outcome, string? Via, string? Reason, string? After);
}
