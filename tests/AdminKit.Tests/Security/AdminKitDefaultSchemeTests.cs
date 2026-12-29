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
