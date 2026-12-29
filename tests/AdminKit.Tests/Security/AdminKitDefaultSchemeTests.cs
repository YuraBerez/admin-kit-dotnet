using AdminKit.Hosting;
using AdminKit.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Security;

// One class, so the tests that set the global AppContext switch do not run in parallel with the others.
public sealed class AdminKitDefaultSchemeTests
{
    [Fact]
    public void A_single_host_scheme_without_a_default_stays_the_default()
    {
        var options = Options(s => s.AddAuthentication().AddCookie("Host"));

        Assert.Equal("Host", options.DefaultScheme);
    }

    [Fact]
    public void An_explicit_host_default_is_kept()
    {
        var options = Options(s => s.AddAuthentication("Host").AddCookie("Host").AddCookie("Other"));

        Assert.Equal("Host", options.DefaultScheme);
    }

    [Fact]
    public void An_explicit_authenticate_scheme_is_kept_and_no_default_is_added()
    {
        var options = Options(s => s.AddAuthentication(o => o.DefaultAuthenticateScheme = "Host").AddCookie("Host"));

        Assert.Null(options.DefaultScheme);
        Assert.Equal("Host", options.DefaultAuthenticateScheme);
    }

    [Fact]
    public void Two_host_schemes_without_a_default_get_no_default()
    {
        var options = Options(s => s.AddAuthentication().AddCookie("Host").AddCookie("Other"));

        Assert.Null(options.DefaultScheme);
    }

    [Fact]
    public void A_host_without_a_scheme_gets_no_default()
    {
        var options = Options(_ => { });

        Assert.Null(options.DefaultScheme);
    }

    [Fact]
    public void The_suppress_switch_turns_it_off()
    {
        AppContext.SetSwitch(AdminKitDefaultScheme.SuppressAutoDefaultSchemeSwitch, true);
        try
        {
            var options = Options(s => s.AddAuthentication().AddCookie("Host"));

            Assert.Null(options.DefaultScheme);
        }
        finally
        {
            AppContext.SetSwitch(AdminKitDefaultScheme.SuppressAutoDefaultSchemeSwitch, false);
        }
    }

    [Fact]
    public async Task No_host_scheme_and_a_branch_endpoint_keep_the_admin_challenge_but_no_default_authenticate_scheme()
    {
        using var provider = Provider(Bearer);

        var options = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Equal(AdminKitAuthentication.Scheme, options.DefaultChallengeScheme);
        Assert.Null(options.DefaultScheme);
        Assert.Null(options.DefaultAuthenticateScheme);
        Assert.Null(options.DefaultSignInScheme);
        Assert.Null(options.DefaultSignOutScheme);
        Assert.Null(options.DefaultForbidScheme);
        var schemes = provider.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Null(await schemes.GetDefaultAuthenticateSchemeAsync());
        Assert.Equal(AdminKitAuthentication.Scheme, (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
        Assert.Equal(AdminKitAuthentication.Scheme, (await schemes.GetDefaultForbidSchemeAsync())?.Name);
    }

    [Fact]
    public async Task No_host_scheme_and_no_branch_endpoint_keep_the_implicit_admin_default()
    {
        using var provider = Provider(_ => { });

        Assert.Null(provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultChallengeScheme);
        var schemes = provider.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Equal(AdminKitAuthentication.Scheme, (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name);
        Assert.Equal(AdminKitAuthentication.Scheme, (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
    }

    [Fact]
    public async Task One_host_scheme_and_a_branch_endpoint_keep_the_host_scheme_as_the_default()
    {
        using var provider = Provider(s =>
        {
            s.AddAuthentication().AddCookie("Host");
            Bearer(s);
        });

        Assert.Equal("Host", provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value.DefaultScheme);
        var schemes = provider.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Equal("Host", (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name);
        Assert.Equal("Host", (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
        Assert.Equal("Host", (await schemes.GetDefaultForbidSchemeAsync())?.Name);
    }

    [Fact]
    public async Task Two_host_schemes_and_a_branch_endpoint_get_no_default()
    {
        using var provider = Provider(s =>
        {
            s.AddAuthentication().AddCookie("Host").AddCookie("Other");
            Bearer(s);
        });

        var options = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Null(options.DefaultScheme);
        Assert.Null(options.DefaultChallengeScheme);
        Assert.Null(await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetDefaultAuthenticateSchemeAsync());
    }

    [Fact]
    public void An_explicit_host_default_with_a_branch_endpoint_is_kept()
    {
        var options = Options(s =>
        {
            s.AddAuthentication("Host").AddCookie("Host");
            Bearer(s);
        });

        Assert.Equal("Host", options.DefaultScheme);
        Assert.Null(options.DefaultChallengeScheme);
    }

    [Fact]
    public void The_suppress_switch_turns_it_off_also_with_a_branch_endpoint()
    {
        AppContext.SetSwitch(AdminKitDefaultScheme.SuppressAutoDefaultSchemeSwitch, true);
        try
        {
            var options = Options(Bearer);

            Assert.Null(options.DefaultScheme);
            Assert.Null(options.DefaultChallengeScheme);
        }
        finally
        {
            AppContext.SetSwitch(AdminKitDefaultScheme.SuppressAutoDefaultSchemeSwitch, false);
        }
    }

    [Fact]
    public void The_admin_scheme_and_policy_are_registered()
    {
        using var provider = Provider(s => s.AddAuthentication().AddCookie("Host"));

        var cookie = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AdminKitAuthentication.Scheme);
        Assert.Equal("__Secure-AdminKit", cookie.Cookie.Name);
        Assert.True(cookie.Cookie.HttpOnly);
        Assert.Equal(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always, cookie.Cookie.SecurePolicy);
        Assert.Equal(Microsoft.AspNetCore.Http.SameSiteMode.Strict, cookie.Cookie.SameSite);
        Assert.Null(cookie.Cookie.Path);
        Assert.Equal("/login", cookie.LoginPath);

        var policy = provider.GetRequiredService<IOptions<Microsoft.AspNetCore.Authorization.AuthorizationOptions>>().Value
            .GetPolicy(AdminKitAuthentication.Policy);
        Assert.NotNull(policy);
        Assert.Equal([AdminKitAuthentication.Scheme], policy.AuthenticationSchemes);
        Assert.Single(policy.Requirements);
    }

    /// <summary>A branch endpoint with its own scheme, as a friend assembly registers it.</summary>
    private static void Bearer(IServiceCollection services)
    {
        services.AddAuthentication().AddCookie("Bearer.Test");
        services.AddSingleton(new AdminBranchEndpoint("/adminkit_mcp", "Bearer.Test", "Bearer.Test", _ => { }));
    }

    private static AuthenticationOptions Options(Action<IServiceCollection> host)
    {
        using var provider = Provider(host);
        return provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
    }

    private static ServiceProvider Provider(Action<IServiceCollection> host)
    {
        var services = new ServiceCollection();
        host(services);
        services.AddAdminKit(o =>
        {
            o.UsePostgreSql("Host=localhost");
            o.TotpIssuer = "Example Admin";
        });
        return services.BuildServiceProvider();
    }
}
