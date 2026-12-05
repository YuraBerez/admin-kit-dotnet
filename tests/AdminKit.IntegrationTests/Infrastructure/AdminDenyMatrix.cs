using System.Net;
using AdminKit.Authorization;
using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Users;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>A routable admin page and a URL that opens it (relative to the admin prefix).</summary>
/// <param name="UserType">For a per-type page: the <c>type</c> route value of the URL (registered or not).</param>
/// <param name="Entity">For a per-entity page: the <c>entity</c> route value of the URL (registered or not).</param>
internal sealed record DenyCase(Type Page, string Url, string? UserType = null, string? Entity = null);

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

        // A per-type page needs a case per registered type, an unknown type and a registered key in another case.
        var userTypes = host.Services.GetRequiredService<AdminUserTypeCatalog>();
        foreach (var page in registry.Pages.Values.Where(r => r.Access == AdminPageAccess.UserType).Select(r => r.Page))
        {
            var types = cases.Where(c => c.Page == page).Select(c => c.UserType).ToList();
            Assert.True(userTypes.Types.All(t => types.Contains(t.Key)), $"{page.Name}: a deny-matrix case is missing for a registered user type.");
            Assert.Contains(types, t => t is not null && userTypes.Find(t) is null && userTypes.Find(t.ToLowerInvariant()) is null);
            Assert.Contains(types, t => t is not null && userTypes.Find(t) is null && userTypes.Find(t.ToLowerInvariant()) is not null);
        }

        // A per-entity page needs a case per registered entity, an unknown key and a registered key in another case.
        var entities = host.Services.GetRequiredService<AdminEntityCatalog>();
        foreach (var page in registry.Pages.Values.Where(r => r.Access == AdminPageAccess.Entity).Select(r => r.Page))
        {
            var keys = cases.Where(c => c.Page == page).Select(c => c.Entity).ToList();
            Assert.True(entities.Entities.All(e => keys.Contains(e.Key)), $"{page.Name}: a deny-matrix case is missing for a registered entity.");
            Assert.Contains(keys, k => k is not null && entities.Find(k) is null && entities.Find(k.ToLowerInvariant()) is null);
            Assert.Contains(keys, k => k is not null && entities.Find(k) is null && entities.Find(k.ToLowerInvariant()) is not null);
        }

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

            if (rule.Access == AdminPageAccess.UserType)
            {
                await UserTypeCaseAsync(host, client, db, prefix, url, @case, rule, userTypes, because);
                continue;
            }

            if (rule.Access == AdminPageAccess.Entity)
            {
                await EntityCaseAsync(host, client, db, url, @case, rule, entities, because);
                continue;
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
            var marker = $"data-adminkit-widget=\"{widget.Id}\"";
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

    // The endpoint needs a signed-in admin; the route view checks users.<type>.<verb> before the page renders
    // and shows the access-denied or not-found content in the layout (no redirect).
    private static async Task UserTypeCaseAsync(TestHostFactory host, HttpClient client, string db, string prefix, string url, DenyCase @case, AdminPageRule rule, AdminUserTypeCatalog userTypes, string because)
    {
        if (userTypes.Find(@case.UserType) is not { } type)
        {
            var body = await BodyAsync(client, url, host.AdminCookie(await RoleRows.SuperAdminAsync(db), mfa: true), because + " (unknown type)");
            Assert.True(body.Contains("adminkit-route-not-found", StringComparison.Ordinal), $"{because}: an unknown type must show the not-found content.");
            Assert.DoesNotContain("adminkit-route-denied", body, StringComparison.Ordinal);
            return;
        }

        var permission = type.Permission(rule.UserTypeVerb!);
        var other = userTypes.Types.First(t => t.Key != type.Key).Permission(rule.UserTypeVerb!);
        AssertDeniedContent(await BodyAsync(client, url, host.AdminCookie(Guid.NewGuid(), mfa: true), because + " (no roles)"), because + " (no roles)");
        AssertDeniedContent(await BodyAsync(client, url, host.AdminCookie(await RoleRows.AdminWithAsync(db, other), mfa: true), because + " (other type)"), because + " (other type)");

        var holder = await RoleRows.AdminWithAsync(db, permission);
        var opened = await BodyAsync(client, url, host.AdminCookie(holder, mfa: true), because + " (holder)");
        Assert.DoesNotContain("adminkit-route-denied", opened, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-route-not-found", opened, StringComparison.Ordinal);

        // The user tabs of the detail page: a tab renders only with its own permission, also for a holder of the page.
        var tabs = host.Services.GetRequiredService<AdminModuleCatalog>().UserTabs
            .Where(t => t.Tab.UserType is null || t.Tab.UserType == type.Key).Select(t => t.Tab.Permission).Distinct().ToList();
        if (@case.Page == typeof(AdminKit.Shell.UserDetail) && tabs.Count > 0)
        {
            Assert.True(opened.Contains("adminkit-user-header", StringComparison.Ordinal), $"{because}: the holder must see the user.");
            Assert.False(opened.Contains("adminkit-user-tabs", StringComparison.Ordinal), $"{because}: a tab rendered without its permission.");
            var withTabs = await RoleRows.AdminWithAsync(db, [permission, .. tabs]);
            var tabbed = await BodyAsync(client, url, host.AdminCookie(withTabs, mfa: true), because + " (holder with the tab permissions)");
            Assert.True(tabbed.Contains("adminkit-user-tabs", StringComparison.Ordinal), $"{because}: the tabs must render with their permissions.");
            var tabOnly = await BodyAsync(client, url, host.AdminCookie(await RoleRows.AdminWithAsync(db, [.. tabs]), mfa: true), because + " (tab permissions only)");
            AssertDeniedContent(tabOnly, because + " (tab permissions only)");
        }
    }

    // As a per-type page: the route view checks entities.<key>.<verb> and shows the access-denied or not-found content.
    private static async Task EntityCaseAsync(TestHostFactory host, HttpClient client, string db, string url, DenyCase @case, AdminPageRule rule, AdminEntityCatalog entities, string because)
    {
        if (entities.Find(@case.Entity) is not { } entity)
        {
            var body = await BodyAsync(client, url, host.AdminCookie(await RoleRows.SuperAdminAsync(db), mfa: true), because + " (unknown entity)");
            Assert.True(body.Contains("adminkit-route-not-found", StringComparison.Ordinal), $"{because}: an unknown entity must show the not-found content.");
            Assert.DoesNotContain("adminkit-route-denied", body, StringComparison.Ordinal);
            return;
        }

        var permission = entity.Permission(rule.UserTypeVerb!);
        var other = entities.Entities.First(e => e.Key != entity.Key).Permission(rule.UserTypeVerb!);
        foreach (var (cookie, who) in new[]
        {
            (host.AdminCookie(Guid.NewGuid(), mfa: true), "no roles"),
            (host.AdminCookie(await RoleRows.AdminWithAsync(db, other), mfa: true), "other entity"),
        })
        {
            var denied = await BodyAsync(client, url, cookie, $"{because} ({who})");
            Assert.True(
                denied.Contains("adminkit-route-denied", StringComparison.Ordinal) && !denied.Contains("adminkit-entity-row", StringComparison.Ordinal) && !denied.Contains("adminkit-entity-fields", StringComparison.Ordinal),
                $"{because} ({who}): expected the access-denied content and no row.");
        }

        var opened = await BodyAsync(client, url, host.AdminCookie(await RoleRows.AdminWithAsync(db, permission), mfa: true), because + " (holder)");
        Assert.DoesNotContain("adminkit-route-denied", opened, StringComparison.Ordinal);
        Assert.DoesNotContain("adminkit-route-not-found", opened, StringComparison.Ordinal);
    }

    private static async Task<string> BodyAsync(HttpClient client, string url, string cookie, string because)
    {
        using var response = await client.GetAsync(url, cookie);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"{because}: got {(int)response.StatusCode} {response.Headers.Location}.");
        return await response.Content.ReadAsStringAsync();
    }

    private static void AssertDeniedContent(string body, string because) =>
        Assert.True(
            body.Contains("adminkit-route-denied", StringComparison.Ordinal)
                && !body.Contains("adminkit-user-row", StringComparison.Ordinal)
                && !body.Contains("adminkit-user-header", StringComparison.Ordinal)
                && !body.Contains("adminkit-user-tabs", StringComparison.Ordinal),
            $"{because}: expected the access-denied content and no user.");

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
