using System.Net;
using AdminKit.Authorization;
using AdminKit.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>A routable admin page and a URL that opens it (relative to the admin prefix).</summary>
internal sealed record DenyCase(Type Page, string Url);

/// <summary>
/// Checks every routable admin page against its access rule with real requests. It fails when a
/// page of the registry has no case, so a new page cannot skip it. #6, #7 and #8 add their cases
/// (and #7 the admin endpoints). It also checks every dashboard widget of the module catalog on the
/// dashboard, so a new widget is covered with no new test code. The host must use the <c>jwt</c>
/// scenario on a migrated database.
/// </summary>
internal static class AdminDenyMatrix
{
    public static async Task RunAsync(TestHostFactory host, string db, IReadOnlyList<DenyCase> cases, string prefix = "/admin")
    {
        var registry = host.Services.GetRequiredService<AdminPermissionRegistry>();
        Assert.Empty(registry.Errors);
        var missing = registry.Pages.Keys.Except(cases.Select(c => c.Page)).Select(t => t.FullName).ToList();
        Assert.True(missing.Count == 0, "Pages without a deny-matrix case: " + string.Join(", ", missing));

        using var client = host.Client();
        var jwt = PipelineHost.Jwt();
        var noRoles = host.AdminCookie(Guid.NewGuid(), mfa: true);

        foreach (var @case in cases)
        {
            var url = prefix + @case.Url;
            var rule = registry.Pages[@case.Page];
            var because = $"{@case.Page.Name} {url}";

            if (rule.Access == AdminPageAccess.Anonymous)
            {
                // An MFA step without a pending sign-in sends the browser back to the login page.
                using var anonymousPage = await client.GetAsync(url);
                var toLogin = anonymousPage.StatusCode == HttpStatusCode.Redirect
                    && anonymousPage.Headers.Location!.AbsolutePath == prefix + "/login";
                Assert.True(anonymousPage.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound || toLogin, $"{because}: anonymous got {(int)anonymousPage.StatusCode}.");
                continue;
            }

            using (var anonymous = await client.GetAsync(url))
            {
                PipelineHost.AssertLoginRedirect(anonymous, prefix + "/login", url);
            }

            using (var hostUser = await client.GetAsync(url, jwt: jwt))
            {
                PipelineHost.AssertLoginRedirect(hostUser, prefix + "/login", url);
            }

            if (rule.Access == AdminPageAccess.AnyAdmin)
            {
                await AssertOpensAsync(client, url, noRoles, because, allowAdminRedirect: true);
                continue;
            }

            var permission = registry.Find(rule.Permission!)!;
            var other = registry.Permissions.Values.First(p => p.Name != permission.Name && !p.SuperAdminOnly).Name;
            AssertAccessDenied(await client.GetAsync(url, noRoles), prefix, url, mfa: false, because + " (no roles)");
            AssertAccessDenied(await client.GetAsync(url, host.AdminCookie(await RoleRows.AdminWithAsync(db, other), mfa: true)), prefix, url, mfa: false, because + " (other permission)");

            var holder = permission.SuperAdminOnly ? await RoleRows.SuperAdminAsync(db) : await RoleRows.AdminWithAsync(db, permission.Name);
            if (permission.Sensitive)
            {
                AssertAccessDenied(await client.GetAsync(url, host.AdminCookie(holder, mfa: false)), prefix, url, mfa: true, because + " (no MFA)");
            }

            await AssertOpensAsync(client, url, host.AdminCookie(holder, mfa: true), because);
        }

        await RunWidgetsAsync(host, db, client, registry, prefix);
    }

    /// <summary>Every widget of the catalog: not rendered without its permission (or without MFA for a sensitive one), rendered with it.</summary>
    private static async Task RunWidgetsAsync(TestHostFactory host, string db, HttpClient client, AdminPermissionRegistry registry, string prefix)
    {
        var catalog = host.Services.GetRequiredService<AdminModuleCatalog>();
        var dashboard = prefix + "/";
        foreach (var widget in catalog.Widgets)
        {
            var marker = $"data-adminkit-widget=\"{widget.Widget.Component.FullName}\"";
            var because = $"widget {widget.Widget.Component.Name}";
            var permission = registry.Find(widget.Widget.Permission)!;
            var other = registry.Permissions.Values.First(p => p.Name != permission.Name && !p.SuperAdminOnly).Name;

            Assert.False(await ShowsAsync(client, dashboard, host.AdminCookie(Guid.NewGuid(), mfa: true), marker), because + " (no roles)");
            Assert.False(await ShowsAsync(client, dashboard, host.AdminCookie(await RoleRows.AdminWithAsync(db, other), mfa: true), marker), because + " (other permission)");

            var holder = permission.SuperAdminOnly ? await RoleRows.SuperAdminAsync(db) : await RoleRows.AdminWithAsync(db, permission.Name);
            if (permission.Sensitive)
            {
                Assert.False(await ShowsAsync(client, dashboard, host.AdminCookie(holder, mfa: false), marker), because + " (no MFA)");
            }

            Assert.True(await ShowsAsync(client, dashboard, host.AdminCookie(holder, mfa: true), marker), because + " (with the permission)");
        }
    }

    private static async Task<bool> ShowsAsync(HttpClient client, string url, string cookie, string marker)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadAsStringAsync()).Contains(marker, StringComparison.Ordinal);
    }

    private static async Task AssertOpensAsync(HttpClient client, string url, string cookie, string because, bool checkContent = true, bool allowAdminRedirect = false)
    {
        using var response = await client.GetAsync(url, cookie);

        // The own-account pages go on to another own-account page (for example the step-up of an
        // admin without an authenticator goes to the enrollment), never to the access-denied page.
        if (allowAdminRedirect && response.StatusCode == HttpStatusCode.Redirect)
        {
            var target = response.Headers.Location!.OriginalString;
            Assert.True(target.Contains("/profile", StringComparison.Ordinal) || target.EndsWith("/login", StringComparison.Ordinal), $"{because}: redirected to {target}.");
            return;
        }

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{because}: expected 200, got {(int)response.StatusCode} {response.Headers.Location}.");
        if (checkContent)
        {
            Assert.DoesNotContain("adminkit-route-denied", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    private static void AssertAccessDenied(HttpResponseMessage response, string prefix, string url, bool mfa, string because)
    {
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{because}: expected a redirect, got {(int)response.StatusCode}.");
            var location = response.Headers.Location!;
            // A page that needs only an MFA session goes to the step-up page.
            Assert.Equal(prefix + (mfa ? "/step-up" : "/access-denied"), location.AbsolutePath);
            var query = "?ReturnUrl=" + Uri.EscapeDataString(url);
            Assert.Equal(query, location.Query);
        }
    }
}
