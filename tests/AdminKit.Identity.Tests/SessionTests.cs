using System.Net;
using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>
/// A block ends a cookie session (docs/plans/identity.md, section 7 "How sessions end"): a small
/// host with Identity cookies and a stamp check on every request, and the AdminKit store on the
/// same database.
/// </summary>
[Collection(PostgresDatabases.Name)]
public sealed class SessionTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Password = "Passw0rd!-example";

    private string _cs = string.Empty;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private IdentityHost _admin = null!;

    public async Task InitializeAsync()
    {
        _cs = await postgres.CreateDatabaseAsync();
        _admin = IdentityHost.Create<TestAppUser, IdentityRole, AppDbContext>(_cs, b => b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o => o.Type.DisplayName = "Customers"));
        await _admin.SeedAsync<AppDbContext>(_ => { });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var services = builder.Services;
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(_cs));
        services.AddIdentityCore<TestAppUser>().AddEntityFrameworkStores<AppDbContext>().AddSignInManager().AddDefaultTokenProviders();
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(o => o.Events.OnRedirectToLogin = c =>
        {
            c.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        services.AddAuthorization();
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapPost("/sign-in", async (SignInManager<TestAppUser> signIn) =>
            (await signIn.PasswordSignInAsync("dana", Password, isPersistent: false, lockoutOnFailure: false)).Succeeded ? Results.Ok() : Results.Unauthorized());
        _app.MapGet("/protected", () => Results.Ok()).RequireAuthorization();
        await _app.StartAsync();
        _client = _app.GetTestClient();

        await using var scope = _app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>();
        Assert.True((await users.CreateAsync(new TestAppUser { Id = "c1", UserName = "dana", Email = "dana@example.com", Kind = "customer" }, Password)).Succeeded);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        await _admin.DisposeAsync();
    }

    [Fact]
    public async Task A_block_ends_the_cookie_session_and_an_unblock_needs_a_new_sign_in()
    {
        var cookie = await SignInAsync();
        Assert.NotNull(cookie);
        Assert.Equal(HttpStatusCode.OK, await GetAsync(cookie));

        Assert.True((await BlockAsync(true)).Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(cookie));
        Assert.Null(await SignInAsync()); // Locked out.

        Assert.True((await BlockAsync(false)).Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAsync(cookie)); // The old cookie has the old stamp.
        var fresh = await SignInAsync();
        Assert.NotNull(fresh);
        Assert.Equal(HttpStatusCode.OK, await GetAsync(fresh));
    }

    private Task<AdminUserResult> BlockAsync(bool blocked) =>
        _admin.WriteAsync<IAdminUserBlockStore>("customer", s => s.SetBlockedAsync(new() { UserId = "c1", Blocked = blocked, Reason = "ticket" }, default));

    private async Task<string?> SignInAsync()
    {
        using var response = await _client.PostAsync(new Uri("/sign-in", UriKind.Relative), null);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return null;
        }

        return response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).Single(c => c.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal));
    }

    private async Task<HttpStatusCode> GetAsync(string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/protected", UriKind.Relative));
        request.Headers.Add("Cookie", cookie);
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }
}
