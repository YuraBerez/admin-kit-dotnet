using System.Reflection;
using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;

namespace AdminKit.Identity.Tests;

/// <summary>
/// Tokens never surface (docs/plans/identity.md, section 8 and section 11, finding 1): a callback
/// that throws with the token in its message, inner exception and data gives an
/// <see cref="AdminIdentityCallbackException"/> without them, and no log line or result holds a token.
/// </summary>
[Collection(PostgresDatabases.Name)]
public sealed class TokenTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Marker = "secret-marker-7f3a";

    private readonly Recorder _calls = new();
    private IdentityHost _host = null!;

    public async Task InitializeAsync()
    {
        var cs = await postgres.CreateDatabaseAsync();
        _host = IdentityHost.Create<TestAppUser, IdentityRole, AppDbContext>(cs, b => b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Customers";
            _calls.Attach(o);
        }));
        await _host.SeedAsync<AppDbContext>(Seed.Users);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("SendEmailChangeConfirmation")]
    [InlineData("NotifyOldEmail")]
    [InlineData("SendPasswordReset")]
    [InlineData("OnBlockChanged")]
    public async Task A_callback_that_throws_with_the_token_gives_an_exception_without_it(string callback)
    {
        var secrets = new List<string> { Marker };
        _calls.OnCall = (name, _) =>
        {
            secrets.AddRange(_calls.Confirmations.Select(c => c.Token).Concat(_calls.Resets.Select(r => r.Token)));
            if (name == callback)
            {
                var secret = secrets[^1];
                var link = "https://example.com/confirm?token=" + Uri.EscapeDataString(secret);
                var inner = new InvalidOperationException("inner " + link);
                var ex = new HttpRequestException("send failed for " + link, inner);
                ex.Data["link"] = link;
                throw ex;
            }
        };

        var thrown = await Assert.ThrowsAsync<AdminIdentityCallbackException>(() => RunAsync(callback));

        Assert.Equal(callback, thrown.CallbackName);
        Assert.Equal(typeof(HttpRequestException).FullName, thrown.InnerExceptionType);
        Assert.Null(thrown.InnerException);
        Assert.Empty(thrown.Data);
        Assert.Equal($"The host callback '{callback}' threw System.Net.Http.HttpRequestException.", thrown.Message);
        AssertNoSecret(secrets, thrown.ToString());
        AssertNoSecret(secrets, string.Join('\n', _host.Logs.Lines));
    }

    [Fact]
    public async Task The_results_and_the_logs_of_a_change_email_and_a_reset_hold_no_token()
    {
        var results = new[]
        {
            await RunAsync("SendEmailChangeConfirmation"),
            await RunAsync("SendPasswordReset"),
        };

        var tokens = _calls.Confirmations.Select(c => c.Token).Concat(_calls.Resets.Select(r => r.Token)).ToList();
        Assert.Equal(2, tokens.Count);
        Assert.All(results, r => Assert.True(r.Succeeded));
        AssertNoSecret(tokens, string.Join('\n', results.Select(r => r.Message + string.Join(',', r.FieldErrors.Values))));
        AssertNoSecret(tokens, string.Join('\n', _host.Logs.Lines));
    }

    [Fact]
    public void No_public_member_outside_the_callback_contexts_returns_a_token()
    {
        Type[] allowed = [typeof(AdminIdentityEmailChangeContext<>), typeof(AdminIdentityPasswordResetContext<>)];
        var offenders = typeof(AdminIdentityCallbackException).Assembly.GetExportedTypes()
            .Where(t => !allowed.Contains(t))
            .SelectMany(t => t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => (t, m)))
            .Where(x => x.m.Name.Contains("Token", StringComparison.OrdinalIgnoreCase) && ReturnType(x.m) != typeof(CancellationToken))
            .Select(x => $"{x.t.Name}.{x.m.Name}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_identity_strings_resolve_through_the_localizer()
    {
        var factory = _host.Services.GetRequiredService<IStringLocalizerFactory>();
        var strings = factory.Create(typeof(AdminIdentityStrings));

        Assert.Equal("User name", strings["identity.field.user_name"].Value);
        Assert.False(strings["identity.reset.no_address"].ResourceNotFound);
        Assert.Equal("Customers", strings["Customers"].Value); // Host text shows as it is.
    }

    private Task<AdminUserResult> RunAsync(string callback) => callback switch
    {
        "SendEmailChangeConfirmation" or "NotifyOldEmail" => _host.WriteAsync<IAdminUserEmailStore>("customer", s => s.RequestEmailChangeAsync(new() { UserId = "c1", NewEmail = "alice.new@example.com", Reason = "r" }, default)),
        "SendPasswordReset" => _host.WriteAsync<IAdminUserPasswordStore>("customer", s => s.SendPasswordResetAsync(new() { UserId = "c1", Reason = "r" }, default)),
        _ => _host.WriteAsync<IAdminUserBlockStore>("customer", s => s.SetBlockedAsync(new() { UserId = "c1", Blocked = true, Reason = "r" }, default)),
    };

    private static void AssertNoSecret(IEnumerable<string> secrets, string text)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Uri.EscapeDataString(secret), text, StringComparison.Ordinal);
        }
    }

    private static Type? ReturnType(MemberInfo member) => member switch
    {
        PropertyInfo p => p.PropertyType,
        MethodInfo m => m.ReturnType,
        FieldInfo f => f.FieldType,
        _ => null,
    };
}
