using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AdminKit.FeatureFlags;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.IntegrationTests.FeatureFlags;

/// <summary>
/// The client endpoint of the feature flags (plan 9, FF22) in a real host: authorization by default, the
/// opt-out, only the public keys, no metadata, <c>ETag</c> and 304, and the values of dynamic keys.
/// </summary>
public sealed class RemoteConfigEndpointTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly IReadOnlyDictionary<string, string?> FlagsOn = new Dictionary<string, string?> { ["AdminKit:FeatureFlags"] = "true" };

    private const string PublicSchema = "{\"type\":\"string\",\"description\":\"A public promo text\",\"public\":true}";
    private const string PrivateSchema = "{\"type\":\"integer\",\"public\":false}";

    // FF22
    [Fact]
    public async Task The_endpoint_needs_authorization_by_default_and_the_opt_out_opens_it()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, extra: FlagsOn);
        using var client = host.Client();

        using var anonymous = await client.GetAsync("/remote-config");
        using var withToken = await client.GetAsync("/remote-config", jwt: PipelineHost.Jwt());
        using var open = await client.GetAsync("/remote-config-open");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withToken.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(await withToken.Content.ReadAsStringAsync(), await open.Content.ReadAsStringAsync());
    }

    // FF22: only the public keys, typed, with no metadata.
    [Fact]
    public async Task The_body_has_only_the_public_keys_typed_by_full_key_and_nothing_else()
    {
        var db = await MigratedDatabaseAsync();
        await InsertAsync(db, "Home:Sections", "declared", "json", "[{\"title\":\"A\"}]", null);
        await InsertAsync(db, "Search:PageSize", "declared", "integer", "50", null);
        await InsertAsync(db, "RemoteConfig:Promo:Text", "dynamic", "string", "On sale", PublicSchema);
        await InsertAsync(db, "RemoteConfig:Hidden", "dynamic", "integer", "5", PrivateSchema);
        await using var host = PipelineHost.Create("jwt", connectionString: db, extra: FlagsOn);
        using var client = host.Client();

        using var response = await client.GetAsync("/remote-config-open");

        var text = await response.Content.ReadAsStringAsync();
        var root = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["values"], root.EnumerateObject().Select(p => p.Name));
        var values = root.GetProperty("values");
        Assert.Equal(["Banner:Text", "Home:Sections", "RemoteConfig:Promo:Text"], values.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Welcome", values.GetProperty("Banner:Text").GetString());
        Assert.Equal("A", values.GetProperty("Home:Sections")[0].GetProperty("title").GetString());
        Assert.Equal("On sale", values.GetProperty("RemoteConfig:Promo:Text").GetString());
        Assert.DoesNotContain("description", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Override", text, StringComparison.Ordinal);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    // FF22: ETag and 304.
    [Fact]
    public async Task The_same_ETag_gives_304_and_a_changed_value_gives_a_new_ETag()
    {
        var db = await MigratedDatabaseAsync();
        await using var host = PipelineHost.Create("jwt", connectionString: db, extra: FlagsOn);
        using var client = host.Client();

        using var first = await client.GetAsync("/remote-config-open");
        var etag = first.Headers.ETag!;
        using var notModified = await SendAsync(client, "/remote-config-open", etag.ToString());
        using var weak = await SendAsync(client, "/remote-config-open", "W/" + etag.Tag);
        using var listed = await SendAsync(client, "/remote-config-open", "\"other\", " + etag.Tag);
        using var star = await SendAsync(client, "/remote-config-open", "*");
        using var different = await SendAsync(client, "/remote-config-open", "\"different\"");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-cache", first.Headers.CacheControl?.ToString());
        Assert.Matches("^\"[0-9a-f]{64}\"$", etag.Tag);
        Assert.All(new[] { notModified, weak, listed, star }, r => Assert.Equal(HttpStatusCode.NotModified, r.StatusCode));
        Assert.Equal(etag.Tag, notModified.Headers.ETag?.Tag);
        Assert.Empty(await notModified.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, different.StatusCode);

        await InsertAsync(db, "RemoteConfig:Promo:Text", "dynamic", "string", "On sale", PublicSchema);
        Assert.True(await host.Services.GetRequiredService<FlagsPoller>().RefreshAsync(CancellationToken.None));
        using var changed = await SendAsync(client, "/remote-config-open", etag.ToString());

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag.Tag, changed.Headers.ETag?.Tag);
        Assert.Contains("On sale", await changed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_GET_is_mapped_and_a_dynamic_row_outside_the_prefix_or_over_the_configuration_gives_nothing()
    {
        var db = await MigratedDatabaseAsync();
        await InsertAsync(db, "Logging:LogLevel:Default", "dynamic", "string", "Trace", PublicSchema);
        await InsertAsync(db, "ConnectionStrings:Main", "dynamic", "string", "x", PublicSchema);
        await using var host = PipelineHost.Create("jwt", connectionString: db, extra: FlagsOn);
        using var client = host.Client();

        using var post = await client.SendAsync(HttpMethod.Post, "/remote-config-open", jwt: PipelineHost.Jwt());
        using var get = await client.GetAsync("/remote-config-open");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        var text = await get.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Logging", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectionStrings", text, StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, string ifNoneMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await client.SendAsync(request);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var db = await postgres.CreateDatabaseAsync();
        Assert.Equal(0, (await AdminKitHosts.RunAsync(o => o.UsePostgreSql(db), "admin-kit", "migrate")).ExitCode);
        return db;
    }

    private static Task InsertAsync(string db, string key, string kind, string type, string value, string? schema) =>
        Sql.ExecAsync(db, """
            INSERT INTO admin.feature_flag_overrides (key, kind, value_schema, value_type, value, reason, updated_at, updated_by, version)
            VALUES (@p0, @p1, CAST(@p2 AS jsonb), @p3, @p4, 'test', now(), 'system:test', 1)
            """, key, kind, (object?)schema ?? DBNull.Value, type, value);
}
