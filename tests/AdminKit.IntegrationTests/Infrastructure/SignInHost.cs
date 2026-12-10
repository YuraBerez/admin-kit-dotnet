using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AdminKit.Auth;
using AdminKit.Cli;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>
/// The test host (scenario <c>plain</c>) with a migrated database and a fake clock, for the sign-in
/// and session tests. Requests go to <c>https://localhost</c>, as a browser after TLS.
/// </summary>
internal sealed class SignInHost : IAsyncDisposable
{
    public const string Password = "correct horse battery staple";
    public const string Origin = "https://localhost";

    private SignInHost(TestHostFactory factory, string database, FakeTimeProvider time)
    {
        Factory = factory;
        Database = database;
        Time = time;
    }

    public TestHostFactory Factory { get; }

    public string Database { get; }

    public FakeTimeProvider Time { get; }

    /// <summary>
    /// Starts a host. <paramref name="options"/> are <see cref="AdminKitOptions"/> keys, for example
    /// <c>Session:IdleTimeout</c>; <paramref name="extra"/> are other host settings; <paramref name="database"/>
    /// is a database to share with another host (default: a new one); <paramref name="kestrel"/>
    /// starts a real server for a browser instead of the test server (on <paramref name="kestrelPort"/>, or a free port when it is 0).
    /// </summary>
    public static async Task<SignInHost> CreateAsync(
        PostgresFixture postgres,
        IReadOnlyDictionary<string, string>? options = null,
        IReadOnlyDictionary<string, string?>? extra = null,
        string? database = null,
        Action<IServiceCollection>? services = null,
        bool kestrel = false,
        int kestrelPort = 0)
    {
        database ??= await postgres.CreateDatabaseAsync();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));
        var settings = new Dictionary<string, string?>
        {
            ["Scenario"] = "plain",
            ["ConnectionStrings:AdminKit"] = database,
            ["AdminKit:ApplyMigrationsOnStart"] = "true",
            ["AdminKit:Options:SignIn:RateLimitPerMinute"] = "100",
        };
        foreach (var (key, value) in options ?? new Dictionary<string, string>())
        {
            settings["AdminKit:Options:" + key] = value;
        }

        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var factory = new TestHostFactory(settings, s =>
        {
            s.AddSingleton<TimeProvider>(time);
            services?.Invoke(s);
        });
        if (kestrel)
        {
            // A real server on a free port, for a browser.
            factory.UseKestrel(kestrelPort);
            factory.StartServer();
        }
        else
        {
            _ = factory.Server;
        }

        return new SignInHost(factory, database, time);
    }

    public Browser NewBrowser() => new(Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri(Origin),
        AllowAutoRedirect = false,
        HandleCookies = false,
    }));

    /// <summary>Creates an active admin through <c>create-superadmin</c> and returns its ID.</summary>
    public async Task<Guid> CreateAdminAsync(string email = "owner@example.com")
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await AdminKitCommandRunner.RunAsync(
            Factory.Services, ["admin-kit", "create-superadmin", "--email", email], output, error, CancellationToken.None,
            TestInput.Environment(AdminAccountCommands.SuperAdminPasswordVariable, Password));
        Assert.True(code == 0, error.ToString());
        return await ScalarAsync<Guid>($"SELECT id FROM admin.admins WHERE normalized_email = '{email.ToUpperInvariant()}'");
    }

    /// <summary>Gives the admin a live TOTP secret and returns the plain secret.</summary>
    public async Task<byte[]> EnableTotpAsync(Guid adminId)
    {
        var secret = RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes);
        var protectedSecret = Factory.Services.GetRequiredService<AdminTotpSecretProtector>().Protect(secret);
        await ExecuteAsync("UPDATE admin.admins SET totp_secret = @value, mfa_enabled = true WHERE id = @id", adminId, protectedSecret);
        return secret;
    }

    public Task SetUnreadableTotpSecretAsync(Guid adminId)
    {
        var other = Microsoft.AspNetCore.DataProtection.DataProtectionProvider.Create("another-application").CreateProtector(AdminTotpSecretProtector.Purpose);
        return ExecuteAsync("UPDATE admin.admins SET totp_secret = @value, mfa_enabled = true WHERE id = @id", adminId, other.Protect(RandomNumberGenerator.GetBytes(AdminTotp.SecretBytes)));
    }

    public async Task<IReadOnlyList<string>> AddRecoveryCodesAsync(Guid adminId)
    {
        var codes = Enumerable.Range(0, AdminSecrets.RecoveryCodeCount).Select(_ => AdminSecrets.CreateRecoveryCode()).ToList();
        await using var connection = await OpenAsync();
        foreach (var code in codes)
        {
            await using var command = new NpgsqlCommand(
                "INSERT INTO admin.admin_recovery_codes (id, admin_id, code_hash, created_at) VALUES (gen_random_uuid(), @id, @hash, now())", connection);
            command.Parameters.AddWithValue("id", adminId);
            command.Parameters.AddWithValue("hash", AdminSecrets.HashRecoveryCode(AdminSecrets.NormalizeRecoveryCode(code)!));
            await command.ExecuteNonQueryAsync();
        }

        return codes;
    }

    public string Code(byte[] secret, TimeSpan offset = default) =>
        AdminTotp.ComputeCode(secret, AdminTotp.GetTimeStep(Time.GetUtcNow() + offset)).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>Signs in with password and TOTP; the browser then holds the full cookie.</summary>
    public async Task<Browser> SignInAsync(string email, byte[] secret, string returnUrl = "")
    {
        var browser = NewBrowser();
        using var password = await browser.SubmitAsync("/admin/login" + returnUrl, ("Email", email), ("Password", Password));
        Assert.Equal("/admin/login/mfa", Browser.Target(password));
        using var mfa = await browser.SubmitAsync("/admin/login/mfa", ("Code", Code(secret)));
        Assert.Equal(HttpStatusCode.Redirect, mfa.StatusCode);
        return browser;
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync() => Factory.DisposeAsync();

    private async Task ExecuteAsync(string sql, Guid adminId, byte[] value)
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", adminId);
        command.Parameters.AddWithValue("value", value);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync();
        return connection;
    }
}

/// <summary>A browser for static SSR forms: a cookie jar, hidden form fields and no redirects.</summary>
internal sealed partial class Browser(HttpClient client) : IDisposable
{
    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);

    public HttpClient Client => client;

    public string? Cookie(string name) => Cookies.GetValueOrDefault(name);

    public Task<HttpResponseMessage> GetAsync(string url, Action<HttpRequestMessage>? configure = null) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, url), configure);

    public Task<HttpResponseMessage> PostAsync(string url, IEnumerable<KeyValuePair<string, string>> form, Action<HttpRequestMessage>? configure = null) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) }, configure);

    /// <summary>GETs the form page, then POSTs its hidden fields (antiforgery token, form name) with <paramref name="fields"/>.</summary>
    public async Task<HttpResponseMessage> SubmitAsync(string url, params (string Name, string Value)[] fields)
    {
        using var page = await GetAsync(url);
        Assert.True(page.StatusCode == HttpStatusCode.OK, $"GET {url} gave {(int)page.StatusCode} {Target(page)}");
        var form = HiddenFields(await page.Content.ReadAsStringAsync());
        foreach (var (name, value) in fields)
        {
            form[name] = value;
        }

        return await PostAsync(url, form);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Action<HttpRequestMessage>? configure = null)
    {
        using (request)
        {
            if (Cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
            }

            configure?.Invoke(request);
            var response = await client.SendAsync(request);
            if (response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var header in values)
                {
                    Apply(header);
                }
            }

            return response;
        }
    }

    /// <summary>The redirect target as a path and query, or null.</summary>
    public static string? Target(HttpResponseMessage response) =>
        response.Headers.Location is not { } location ? null
            : location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString;

    public static Dictionary<string, string> HiddenFields(string html) =>
        HiddenInput().Matches(html).Select(m => m.Value)
            .Select(tag => (Name: Attribute(tag, "name"), Value: Attribute(tag, "value")))
            .Where(f => f.Name is not null)
            .ToDictionary(f => f.Name!, f => f.Value ?? string.Empty, StringComparer.Ordinal);

    public void Dispose() => client.Dispose();

    private static string? Attribute(string tag, string name)
    {
        var match = Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"");
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    private void Apply(string header)
    {
        var pair = header.Split(';')[0];
        var index = pair.IndexOf('=', StringComparison.Ordinal);
        var name = pair[..index].Trim();
        var value = pair[(index + 1)..].Trim();
        var expired = header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase) || header.Contains("max-age=0", StringComparison.OrdinalIgnoreCase);
        if (expired || value.Length == 0)
        {
            Cookies.Remove(name);
        }
        else
        {
            Cookies[name] = value;
        }
    }

    [GeneratedRegex("<input[^>]*type=\"hidden\"[^>]*>")]
    private static partial Regex HiddenInput();
}
