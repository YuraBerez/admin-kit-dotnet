using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Mcp.Tokens;
using AdminKit.Roles;
using AdminKit.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests;

public sealed class SampleHostTests(SampleHostFactory factory) : IClassFixture<SampleHostFactory>
{
    [Fact]
    public async Task Health_endpoint_reaches_PostgreSQL()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Root_redirects_to_the_admin()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin/", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Remote_config_gives_the_public_keys_of_the_sample()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/remote-config", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"values\"", body, StringComparison.Ordinal);
        Assert.Contains("Banner:Text", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Checkout:NewFlow", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_admin_shell_assets_are_served()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/admin/_content/MudBlazor/MudBlazor.min.css", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_identity_member_type_lists_the_seeded_members()
    {
        // The host starts with Identity token providers and its Data Protection keys in the admin
        // schema: the start checks of AdminKit.Identity must not build UserManager (a recursion).
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredKeyedService<IAdminUserStore>("member");

        var list = await store.SearchAsync(new AdminUserQuery { SortBy = "display_name" }, CancellationToken.None);

        Assert.Equal(["casey", "eden", "jordan", "kai", "lou", "noa", "robin.m", "sasha"], list.Items.Select(i => i.DisplayName));
        Assert.True(store is IAdminUserProfileStore and IAdminUserEmailStore and IAdminUserPasswordStore and IAdminUserBlockStore);
    }

    [Fact]
    public async Task The_MCP_endpoint_reads_products_and_a_stale_version_of_update_row_is_a_conflict()
    {
        var token = await SuperAdminTokenAsync();
        using var client = factory.CreateClient();

        var tools = (await CallAsync(client, token, "tools/list", new JsonObject()))["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
        var found = await ToolAsync(client, token, "search_rows", new JsonObject { ["entity"] = "product", ["page_size"] = 1 });
        var id = (string)found["items"]![0]!["id"]!;
        var first = (string)(await ToolAsync(client, token, "get_row", new JsonObject { ["entity"] = "product", ["id"] = id }))["version"]!;

        var updated = await ToolAsync(client, token, "update_row", Update(id, first, 12.5m));
        var stale = await ToolAsync(client, token, "update_row", Update(id, first, 13.5m));
        var second = (string)(await ToolAsync(client, token, "get_row", new JsonObject { ["entity"] = "product", ["id"] = id }))["version"]!;

        Assert.Contains("update_row", tools);
        Assert.DoesNotContain("create_row", tools);
        Assert.DoesNotContain("set_feature_flag", tools);
        Assert.Equal("succeeded", (string)updated["status"]!);
        Assert.Equal("conflict", (string)stale["status"]!);
        Assert.NotEqual(first, second);
    }

    private static JsonObject Update(string id, string version, decimal price) => new()
    {
        ["entity"] = "product",
        ["id"] = id,
        ["changes"] = new JsonObject { ["price"] = price },
        ["version"] = version,
        ["reason"] = "Sample test",
        ["confirm"] = true,
    };

    // A SuperAdmin and a token that is not read only, written as the issue writes them.
    private async Task<string> SuperAdminTokenAsync()
    {
        var services = factory.Services;
        var now = DateTimeOffset.UtcNow;
        var adminId = Guid.CreateVersion7();
        var stamp = AdminSecrets.CreateSecurityStamp();
        var (token, hash, prefix) = McpTokenFormat.Create();
        await using (var db = await services.GetRequiredService<AdminDbContextFactory>().CreateAsync())
        {
            db.Admins.Add(new AdminAccount
            {
                Id = adminId,
                Email = "mcp-sample@example.com",
                NormalizedEmail = "MCP-SAMPLE@EXAMPLE.COM",
                DisplayName = "MCP sample",
                PasswordHash = "unused",
                PasswordChangedAt = now,
                SecurityStamp = AdminSecrets.CreateSecurityStamp(),
                TokenStamp = stamp,
                IsActive = true,
                CreatedAt = now,
                CreatedBy = "system:test",
                Version = 1,
            });
            db.RoleAssignments.Add(new AdminRoleAssignment { AdminId = adminId, RoleId = AdminBuiltInRoleIds.SuperAdmin, AssignedAt = now, AssignedBy = "system:test" });
            db.McpTokens.Add(new AdminMcpToken
            {
                Id = Guid.CreateVersion7(),
                AdminId = adminId,
                Name = "sample test",
                TokenHash = hash,
                Prefix = prefix,
                TokenStamp = stamp,
                ReadOnly = false,
                CreatedAt = now,
                ExpiresAt = now.AddDays(1),
            });
            await db.SaveChangesAsync();
        }

        services.GetRequiredService<AdminPermissionCache>().Invalidate();
        return token;
    }

    private static async Task<JsonObject> ToolAsync(HttpClient client, string token, string name, JsonObject arguments)
    {
        var result = await CallAsync(client, token, "tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments });
        Assert.NotEqual(true, (bool?)result["isError"]);
        return result["structuredContent"]!["data"]!.AsObject();
    }

    private static async Task<JsonObject> CallAsync(HttpClient client, string token, string method, JsonObject parameters)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/admin/adminkit_mcp", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.TrimStart().StartsWith('{')
            ? text
            : text.Split('\n').Last(l => l.StartsWith("data:", StringComparison.Ordinal))["data:".Length..];
        return JsonNode.Parse(json)!["result"]!.AsObject();
    }
}
