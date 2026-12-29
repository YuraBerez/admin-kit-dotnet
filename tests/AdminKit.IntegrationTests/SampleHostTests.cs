using System.Net;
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
}
