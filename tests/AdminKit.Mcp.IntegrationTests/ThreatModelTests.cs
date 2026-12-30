using System.Net;
using AdminKit.Accounts;
using AdminKit.Auth;
using AdminKit.Authorization;
using AdminKit.Mcp.IntegrationTests.Infrastructure;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tokens;
using AdminKit.Mcp.Tools;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using static AdminKit.Mcp.IntegrationTests.Infrastructure.Calls;

namespace AdminKit.Mcp.IntegrationTests;

/// <summary>
/// The threat-model suite of ADR-0024 ("Verification"): one test for each abuse case, end to end over HTTP on Kestrel
/// with the real token authenticator, the real tools and a real database (PostgreSQL; the <c>byte[]</c> row version
/// on SQL Server). It pins the claim "MCP cannot do more than the UI". Each test name states the abuse case.
/// </summary>
public sealed class ThreatModelTests(DatabaseServers servers) : IClassFixture<DatabaseServers>
{
    private const string FlagsView = "flags.view";
    private const string FlagsManage = "flags.manage";
    private const string OrdersRead = "entities.orders.read";
    private const string OrdersUpdate = "entities.orders.update";
    private const string OrdersExport = "entities.orders.export";
    private const string CustomersRead = "entities.customers.read";
    private const string CustomersUpdate = "entities.customers.update";
    private const string ProductsRead = "entities.products.read";
    private const string ProductsUpdate = "entities.products.update";
    private const string NewPassword = "violet kettle orbit 9061";

    /// <summary>Past the token cache of an instance (<see cref="McpTokenCache.Lifetime"/>).</summary>
    private static readonly TimeSpan PastCache = McpTokenCache.Lifetime + TimeSpan.FromSeconds(1);

    private static DateTimeOffset Start => DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    // ---- Endpoint authentication ------------------------------------------------------------------------------

    [Fact]
    public async Task The_cookie_of_admin_A_with_the_token_of_admin_B_gets_401_and_reaches_no_service()
    {
        await using var host = await StartAsync();
        var adminA = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var adminB = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var cookieA = host.Cookie(await host.SessionAsync(adminA));
        var tokenB = await host.IssueAsync(adminB);

        using var response = await host.PostAsync("Bearer " + tokenB.Token, cookieA);
        using var control = await host.GetPageAsync("/admin/profile", cookieA);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer error=\"invalid_request\"", response.Headers.WwwAuthenticate.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        // The cookie is a valid admin session elsewhere, and the token authenticator never ran (no last use).
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
        Assert.Null(await LastUsedAsync(host, tokenB.Id));
    }

    [Fact]
    public async Task The_cookie_only_gets_401_with_no_login_redirect_and_no_cookie_renewal()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var cookie = host.Cookie(await host.SessionAsync(admin));

        // Past half of the idle limit: the cookie handler renews the cookie of a page request.
        time.Advance(TimeSpan.FromMinutes(16));
        using var response = await host.PostAsync(null, cookie);
        using var control = await host.GetPageAsync("/admin/profile", cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
        Assert.True(control.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task An_Origin_header_gets_403_also_with_a_valid_token()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin);

        using var withOrigin = await host.PostAsync("Bearer " + token.Token, origin: "https://app.example.com");
        using var control = await host.PostAsync("Bearer " + token.Token);

        Assert.Equal(HttpStatusCode.Forbidden, withOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.OK, control.StatusCode);
    }

    [Fact]
    public async Task No_token_gets_401()
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(null);

        AssertBearer401(response);
    }

    [Theory]
    [InlineData("Bearer akmcp_not-a-real-token")]
    [InlineData("Bearer ")]
    [InlineData("Basic YWRhOnNlY3JldA==")]
    public async Task A_bad_token_gets_401(string authorization)
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync(authorization);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task An_unknown_token_of_the_right_shape_gets_401()
    {
        await using var host = await StartAsync();

        using var response = await host.PostAsync("Bearer " + McpTokenFormat.Create().Token);

        AssertBearer401(response);
    }

    [Fact]
    public async Task A_revoked_token_gets_401()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin);
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync("Bearer " + token.Token)).StatusCode);

        await host.RevokeAsync(admin, token.Id);
        using var response = await host.PostAsync("Bearer " + token.Token);

        AssertBearer401(response);
    }

    [Fact]
    public async Task An_expired_token_gets_401()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin, lifetime: McpTokenLifetime.OneDay);

        time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));
        using var response = await host.PostAsync("Bearer " + token.Token);

        AssertBearer401(response);
    }

    [Fact]
    public async Task An_idle_token_unused_for_7_days_gets_401()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin, lifetime: McpTokenLifetime.ThirtyDays);
        time.Advance(TimeSpan.FromDays(6));
        Assert.Equal(HttpStatusCode.OK, (await host.PostAsync("Bearer " + token.Token)).StatusCode);

        time.Advance(TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        using var response = await host.PostAsync("Bearer " + token.Token);

        AssertBearer401(response);
    }

    // ---- Token issue: a stolen session -------------------------------------------------------------------------

    [Fact]
    public async Task A_copied_cookie_session_without_the_proof_or_with_a_wrong_proof_gets_no_token()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        await using var scope = host.Scope(await host.SessionAsync(admin));
        var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();

        var none = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Stolen", McpTokenLifetime.OneDay), null, default));
        var wrong = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Stolen", McpTokenLifetime.OneDay), "wrong horse battery staple 1", default));

        Assert.Equal(McpTokenException.ProofRequired, none.Code);
        Assert.Equal(McpTokenException.ProofFailed, wrong.Code);
        Assert.Equal(0, await TokenCountAsync(host, admin));
        Assert.Equal(1, (await host.RowAsync(admin)).AccessFailedCount);
    }

    [Fact]
    public async Task A_copied_cookie_after_sign_out_everywhere_gets_session_ended_and_cannot_lock_the_admin_out()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var stolen = await host.SessionAsync(admin);
        await host.InUnitAsync((db, ct) => db.Admins.Where(a => a.Id == admin).ExecuteUpdateAsync(s => s.SetProperty(a => a.SecurityStamp, "after-sign-out-everywhere"), ct));
        await using var scope = host.Scope(stolen);
        var service = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();

        for (var i = 0; i < 8; i++)
        {
            var error = await Assert.ThrowsAsync<McpTokenException>(() => service.IssueAsync(new McpTokenRequest("Stolen", McpTokenLifetime.OneDay), "guess " + i, default));
            Assert.Equal(McpTokenException.SessionEnded, error.Code);
        }

        var row = await host.RowAsync(admin);
        Assert.Equal(0, row.AccessFailedCount);
        Assert.Null(row.LockoutEnd);
        Assert.Equal(0, await TokenCountAsync(host, admin));
    }

    // ---- Revoke and stamp changes ------------------------------------------------------------------------------

    [Fact]
    public async Task A_token_revoked_on_another_instance_inside_the_cache_window_cannot_write_or_reveal()
    {
        var time = new ManualTime(Start);
        var connection = await servers.CreateDatabaseAsync(Provider.PostgreSql);
        await using var first = await KitHost.StartAsync(Provider.PostgreSql, connection, time);
        await first.SeedAsync();
        await using var second = await KitHost.StartAsync(Provider.PostgreSql, connection, time);
        var admin = await first.AdminAsync(McpPermissions.Use, FlagsView, FlagsManage, OrdersRead, OrdersUpdate);
        var token = await first.IssueAsync(admin, readOnly: false);
        await using var client = await second.McpAsync(token.Token);
        await DataAsync(client, EntityReadTools.WhoamiName);

        // The revoke runs on the first instance; the second one has the token in its cache.
        await first.RevokeAsync(admin, token.Id);
        await DataAsync(client, EntityReadTools.WhoamiName);
        var write = await ErrorAsync(client, "set_feature_flag", SetFlag());
        var reveal = await ErrorAsync(client, EntityReadTools.GetName, GetRow("orders", "1", reveal: true));
        time.Advance(PastCache);
        using var later = await second.PostAsync("Bearer " + token.Token);

        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, write);
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, reveal);
        Assert.Empty(await FlagRowsAsync(second));
        AssertBearer401(later);
    }

    [Fact]
    public async Task A_password_change_refuses_a_write_and_a_reveal_at_once_and_the_token_gets_401_after_the_cache()
    {
        await AssertStampChangeAsync(async (host, admin) =>
        {
            var user = await host.SessionAsync(admin);
            await using var scope = host.Scope(user);
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user };
            await scope.ServiceProvider.GetRequiredService<AdminProfileService>().ChangePasswordAsync(http, KitHost.Password, NewPassword, default);
        });
    }

    [Fact]
    public async Task Sign_out_everywhere_refuses_a_write_and_a_reveal_at_once_and_the_token_gets_401_after_the_cache()
    {
        await AssertStampChangeAsync(async (host, admin) =>
        {
            var user = await host.SessionAsync(admin);
            await using var scope = host.Scope(user);
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user };
            await scope.ServiceProvider.GetRequiredService<AdminProfileService>().SignOutOtherSessionsAsync(http, default);
        });
    }

    [Fact]
    public async Task A_plain_sign_out_keeps_the_token_working()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, FlagsView, FlagsManage, OrdersRead, OrdersUpdate);
        var token = await host.IssueAsync(admin, readOnly: false);

        var user = await host.SessionAsync(admin);
        await using (var scope = host.Scope(user))
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = user };
            await scope.ServiceProvider.GetRequiredService<AdminSignInService>().SignOutAsync(http);
        }

        time.Advance(PastCache);
        await using var client = await host.McpAsync(token.Token);
        var reveal = await DataAsync(client, EntityReadTools.GetName, GetRow("orders", "1", reveal: true));

        Assert.Equal(Shop.SecretMarker + "1", reveal.GetProperty("values").GetProperty("secret").GetString());
    }

    // ---- Permissions, masking and opt-ins ---------------------------------------------------------------------

    [Fact]
    public async Task A_token_outside_its_mfa_until_window_gets_mfa_required_for_audit_read_and_a_plain_read_passes()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, AdminKitPermissions.AuditRead, OrdersRead);
        var token = await host.IssueAsync(admin, mfa: true);
        await using var client = await host.McpAsync(token.Token);
        await DataAsync(client, AuditTools.SearchName);

        time.Advance(token.MfaUntil!.Value - time.GetUtcNow() + TimeSpan.FromSeconds(1));
        var audit = await ErrorAsync(client, AuditTools.SearchName);
        var read = await DataAsync(client, EntityReadTools.SearchName, Search("orders", 5));

        Assert.Equal(AdminMcpErrorCodes.MfaRequired, audit);
        Assert.Contains("A-001", read.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sensitive_value_of_an_entity_without_RevealSensitive_is_masked_for_an_admin_with_update()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, CustomersRead, CustomersUpdate);
        var token = await host.IssueAsync(admin, readOnly: false);
        await using var client = await host.McpAsync(token.Token);

        var row = await DataAsync(client, EntityReadTools.GetName, GetRow("customers", "1"));
        var page = await DataAsync(client, EntityReadTools.SearchName, Search("customers", 5));
        var reveal = await ErrorAsync(client, EntityReadTools.GetName, GetRow("customers", "1", reveal: true));

        Assert.Equal("***", row.GetProperty("values").GetProperty("card_number").GetString());
        Assert.DoesNotContain(Shop.CardMarker, row.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("***", page.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(Shop.CardMarker, page.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(AdminMcpErrorCodes.RevealNotAllowed, reveal);
    }

    [Fact]
    public async Task A_reveal_with_a_read_only_token_is_refused()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead, OrdersUpdate);
        var readOnly = await host.IssueAsync(admin, readOnly: true);
        var writer = await host.IssueAsync(admin, readOnly: false);
        await using var readOnlyClient = await host.McpAsync(readOnly.Token);
        await using var writerClient = await host.McpAsync(writer.Token);

        var refused = await ErrorAsync(readOnlyClient, EntityReadTools.GetName, GetRow("orders", "1", reveal: true));
        var control = await DataAsync(writerClient, EntityReadTools.GetName, GetRow("orders", "1", reveal: true));

        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, refused);
        Assert.Equal(Shop.SecretMarker + "1", control.GetProperty("values").GetProperty("secret").GetString());
    }

    [Fact]
    public async Task A_write_with_a_read_only_token_is_not_in_tools_list_and_the_call_is_refused()
    {
        await using var host = await StartAsync();
        var admin = await host.AdminAsync(McpPermissions.Use, FlagsView, FlagsManage, OrdersRead, OrdersUpdate);
        var readOnly = await host.IssueAsync(admin, readOnly: true);
        var writer = await host.IssueAsync(admin, readOnly: false);
        await using var readOnlyClient = await host.McpAsync(readOnly.Token);
        await using var writerClient = await host.McpAsync(writer.Token);
        string[] writeTools = ["set_feature_flag", "reset_feature_flag", EntityWriteTools.UpdateName];

        var listed = await ToolNamesAsync(readOnlyClient);
        var control = await ToolNamesAsync(writerClient);
        var flag = await ErrorAsync(readOnlyClient, "set_feature_flag", SetFlag());
        var update = await ErrorAsync(readOnlyClient, EntityWriteTools.UpdateName, Update("orders", "1", new() { ["number"] = "B-1" }, await VersionAsync(readOnlyClient, "orders", "1")));

        Assert.All(writeTools, t => Assert.DoesNotContain(t, listed));
        Assert.All(writeTools, t => Assert.Contains(t, control));
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, flag);
        Assert.Equal(AdminMcpErrorCodes.ReadOnlyToken, update);
        Assert.Empty(await FlagRowsAsync(host));
        Assert.Equal("A-001", (await OrderAsync(host, 1)).Number);
    }

    // ---- Isolation from a host MCP server ---------------------------------------------------------------------

    [Fact]
    public async Task A_host_tool_on_the_admin_endpoint_and_an_admin_tool_on_a_host_MapMcp_endpoint_are_not_listed_and_their_calls_fail()
    {
        var hostCalls = 0;
        await using var host = await StartAsync(
            services: s =>
            {
                s.AddSingleton(McpServerTool.Create(
                    () =>
                    {
                        Interlocked.Increment(ref hostCalls);
                        return "host";
                    },
                    new McpServerToolCreateOptions { Name = "host_echo" }));
                s.AddMcpServer().WithHttpTransport();
            },
            map: app => app.MapMcp("/mcp"));
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin);
        await using var adminClient = await host.McpAsync(token.Token);
        await using var hostClient = await host.AnonymousMcpAsync("/mcp");

        var adminTools = await ToolNamesAsync(adminClient);
        var hostTools = await ToolNamesAsync(hostClient);
        await Assert.ThrowsAnyAsync<McpException>(() => adminClient.CallToolAsync("host_echo").AsTask());
        await Assert.ThrowsAnyAsync<McpException>(() => hostClient.CallToolAsync(EntityReadTools.WhoamiName).AsTask());
        await Assert.ThrowsAnyAsync<McpException>(() => hostClient.CallToolAsync(EntityReadTools.GetName, GetRow("orders", "1")).AsTask());

        Assert.DoesNotContain("host_echo", adminTools);
        Assert.Contains(EntityReadTools.WhoamiName, adminTools);
        Assert.Equal(["host_echo"], hostTools);
        Assert.Equal(0, hostCalls);
    }

    // ---- Row budget ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_row_budget_refuses_after_the_budget_but_not_for_an_admin_with_export_in_an_MFA_window()
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time, orders: 60, mcp: m => m.RowBudgetPerHour = 50);
        var reader = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var exporter = await host.AdminAsync(McpPermissions.Use, OrdersRead, OrdersExport);
        var readerToken = await host.IssueAsync(reader);
        var exporterToken = await host.IssueAsync(exporter, mfa: true);
        await using var readerClient = await host.McpAsync(readerToken.Token);
        await using var exporterClient = await host.McpAsync(exporterToken.Token);

        await DataAsync(readerClient, EntityReadTools.SearchName, Search("orders", 50));
        var refused = await ErrorAsync(readerClient, EntityReadTools.SearchName, Search("orders", 1));
        for (var i = 0; i < 3; i++)
        {
            await DataAsync(exporterClient, EntityReadTools.SearchName, Search("orders", 50));
        }

        // After the MFA window the export permission does not count: the budget applies again.
        time.Advance(exporterToken.MfaUntil!.Value - time.GetUtcNow() + TimeSpan.FromSeconds(1));

        // The aggregated read entries of the jump: the flusher runs on real timers, the reads are gated until they are written.
        await host.Services.GetRequiredService<McpAuditFlusher>().FlushAsync(all: false, CancellationToken.None);
        await DataAsync(exporterClient, EntityReadTools.SearchName, Search("orders", 50));
        var afterWindow = await ErrorAsync(exporterClient, EntityReadTools.SearchName, Search("orders", 1));

        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, refused);
        Assert.Equal(AdminMcpErrorCodes.RowBudgetExceeded, afterWindow);
    }

    // ---- update_row and the row version ------------------------------------------------------------------------

    [Fact]
    public async Task Update_row_without_a_version_is_an_invalid_argument_and_changes_nothing()
    {
        await using var host = await StartAsync();
        await using var client = await WriterAsync(host, OrdersRead, OrdersUpdate);

        var (result, json) = await CallAsync(client, EntityWriteTools.UpdateName, Update("orders", "1", new() { ["number"] = "B-1" }, version: null));

        Assert.True(result.IsError ?? false, json.GetRawText());
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, json.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("version", json.GetProperty("error").GetProperty("argument").GetString());
        Assert.Equal("A-001", (await OrderAsync(host, 1)).Number);
    }

    [Fact]
    public async Task Update_row_with_a_stale_version_is_a_conflict_and_the_current_version_passes()
    {
        await using var host = await StartAsync();
        await using var client = await WriterAsync(host, OrdersRead, OrdersUpdate);
        var current = await VersionAsync(client, "orders", "1");

        var stale = await DataAsync(client, EntityWriteTools.UpdateName, Update("orders", "1", new() { ["number"] = "B-1" }, McpVersion.Encode([4L])));
        Assert.Equal("A-001", (await OrderAsync(host, 1)).Number);
        var good = await DataAsync(client, EntityWriteTools.UpdateName, Update("orders", "1", new() { ["number"] = "B-1" }, current));

        Assert.Equal("conflict", stale.GetProperty("status").GetString());
        Assert.Equal("succeeded", good.GetProperty("status").GetString());
        Assert.Equal("B-1", (await OrderAsync(host, 1)).Number);
    }

    [Fact]
    public async Task Update_row_on_SQL_Server_compares_a_byte_array_rowversion_by_content()
    {
        var time = new ManualTime(Start);
        var connection = await servers.CreateDatabaseAsync(Provider.SqlServer);
        await using var host = await KitHost.StartAsync(Provider.SqlServer, connection, time);
        await host.SeedAsync();
        await using var client = await WriterAsync(host, ProductsRead, ProductsUpdate);
        var current = await VersionAsync(client, "products", "1");
        var bytes = await RowVersionAsync(host);
        var tampered = (byte[])bytes.Clone();
        tampered[^1] ^= 0xFF;

        var missing = await ErrorAsync(client, EntityWriteTools.UpdateName, Update("products", "1", new() { ["name"] = "Desk lamp" }, version: null));
        var wrong = await DataAsync(client, EntityWriteTools.UpdateName, Update("products", "1", new() { ["name"] = "Desk lamp" }, McpVersion.Encode([tampered])));
        // The same bytes in a new array: a compare by reference would refuse it.
        var good = await DataAsync(client, EntityWriteTools.UpdateName, Update("products", "1", new() { ["name"] = "Desk lamp" }, McpVersion.Encode([(byte[])bytes.Clone()])));
        var stale = await DataAsync(client, EntityWriteTools.UpdateName, Update("products", "1", new() { ["name"] = "Floor lamp" }, current));

        Assert.Equal(McpVersion.Encode([bytes]), current);
        Assert.Equal(AdminMcpErrorCodes.InvalidArgument, missing);
        Assert.Equal("conflict", wrong.GetProperty("status").GetString());
        Assert.Equal("succeeded", good.GetProperty("status").GetString());
        Assert.Equal("conflict", stale.GetProperty("status").GetString());
        Assert.Equal("Desk lamp", await ProductNameAsync(host));
        Assert.NotEqual(bytes, await RowVersionAsync(host));
    }

    // ---- Host authentication ----------------------------------------------------------------------------------

    [Fact]
    public async Task A_host_with_one_authentication_scheme_keeps_its_implicit_default_scheme()
    {
        await using var host = await StartAsync(
            services: s => s.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyHandler.Name, null),
            map: app => app.MapGet("/api/me", (HttpContext c) => c.User.Identity!.Name).RequireAuthorization());
        var admin = await host.AdminAsync(McpPermissions.Use, OrdersRead);
        var token = await host.IssueAsync(admin);
        using var client = host.Client();

        using var anonymous = await client.GetAsync(new Uri("/api/me", UriKind.Relative));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        request.Headers.Add(ApiKeyHandler.Header, "key-1");
        using var signedIn = await client.SendAsync(request);
        await using var mcp = await host.McpAsync(token.Token);

        Assert.Equal(ApiKeyHandler.Name, (await host.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetDefaultAuthenticateSchemeAsync())?.Name);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("api-user", await signedIn.Content.ReadAsStringAsync());
        Assert.Contains(EntityReadTools.WhoamiName, await ToolNamesAsync(mcp));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------

    private static Task<int> TokenCountAsync(KitHost host, Guid admin) =>
        host.InUnitAsync((db, ct) => db.McpTokens.CountAsync(t => t.AdminId == admin, ct));

    private async Task<KitHost> StartAsync(ManualTime? time = null, int orders = 3, Action<AdminMcpOptions>? mcp = null, Action<IServiceCollection>? services = null, Action<WebApplication>? map = null)
    {
        var connection = await servers.CreateDatabaseAsync(Provider.PostgreSql);
        var host = await KitHost.StartAsync(Provider.PostgreSql, connection, time ?? new ManualTime(Start), mcp, services, map);
        await host.SeedAsync(orders);
        return host;
    }

    private async Task AssertStampChangeAsync(Func<KitHost, Guid, Task> change)
    {
        var time = new ManualTime(Start);
        await using var host = await StartAsync(time);
        var admin = await host.AdminAsync(McpPermissions.Use, FlagsView, FlagsManage, OrdersRead, OrdersUpdate);
        var token = await host.IssueAsync(admin, readOnly: false);
        await using var client = await host.McpAsync(token.Token);
        await DataAsync(client, EntityReadTools.WhoamiName);
        var before = (await host.RowAsync(admin)).TokenStamp;

        await change(host, admin);
        var write = await ErrorAsync(client, "set_feature_flag", SetFlag());
        var reveal = await ErrorAsync(client, EntityReadTools.GetName, GetRow("orders", "1", reveal: true));
        time.Advance(PastCache);
        using var later = await host.PostAsync("Bearer " + token.Token);

        Assert.NotEqual(before, (await host.RowAsync(admin)).TokenStamp);
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, write);
        Assert.Equal(AdminMcpErrorCodes.TokenNotValid, reveal);
        Assert.Empty(await FlagRowsAsync(host));
        AssertBearer401(later);
    }

    private static async Task<ModelContextProtocol.Client.McpClient> WriterAsync(KitHost host, params string[] permissions)
    {
        var admin = await host.AdminAsync([McpPermissions.Use, .. permissions]);
        var token = await host.IssueAsync(admin, readOnly: false);
        return await host.McpAsync(token.Token);
    }

    private static async Task<string> VersionAsync(ModelContextProtocol.Client.McpClient client, string entity, string id) =>
        (await DataAsync(client, EntityReadTools.GetName, GetRow(entity, id))).GetProperty("version").GetString()!;

    private static void AssertBearer401(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.StartsWith("Bearer", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Null(response.Headers.Location);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    private static async Task<DateTimeOffset?> LastUsedAsync(KitHost host, Guid tokenId)
    {
        await using var db = await host.Services.GetRequiredService<Data.AdminDbContextFactory>().CreateAsync();
        return await db.McpTokens.AsNoTracking().Where(t => t.Id == tokenId).Select(t => t.LastUsedAt).SingleAsync();
    }

    private static async Task<IReadOnlyList<string>> FlagRowsAsync(KitHost host)
    {
        var rows = await host.Services.GetRequiredService<FeatureFlags.IFlagRowReader>().ReadAsync(CancellationToken.None);
        return [.. rows.Select(r => r.Key)];
    }

    private static async Task<Order> OrderAsync(KitHost host, int id)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopDb>().Orders.AsNoTracking().SingleAsync(o => o.Id == id);
    }

    private static async Task<string> ProductNameAsync(KitHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopDb>().Products.AsNoTracking().Where(p => p.Id == 1).Select(p => p.Name).SingleAsync();
    }

    private static async Task<byte[]> RowVersionAsync(KitHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ShopDb>().Products.AsNoTracking().Where(p => p.Id == 1).Select(p => p.RowVersion).SingleAsync())!;
    }

    /// <summary>The one scheme of a host API: a key in a header.</summary>
    private sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "ApiKey";
        public const string Header = "X-Api-Key";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() != "key-1")
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "api-user")], Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new System.Security.Claims.ClaimsPrincipal(identity), Name)));
        }
    }
}
