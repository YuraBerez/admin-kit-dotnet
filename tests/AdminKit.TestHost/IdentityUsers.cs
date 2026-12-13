using System.Collections.Concurrent;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.TestHost;

/// <summary>The app user of the scenario <c>identity-users</c>: two user types (Kind) share one table.</summary>
public sealed class HostUser : IdentityUser
{
    /// <summary><c>customer</c> or <c>partner</c>.</summary>
    public string Kind { get; set; } = "customer";

    /// <summary>When the user was created (UTC). Mapped for <c>customer</c> only: <c>partner</c> has no stats for dates.</summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>The last sign-in (UTC).</summary>
    public DateTimeOffset? LastSignInAt { get; set; }
}

/// <summary>The Identity tables of the scenario <c>identity-users</c>, in the schema <c>app</c>.</summary>
public sealed class HostIdentityDbContext(DbContextOptions<HostIdentityDbContext> options) : IdentityDbContext<HostUser>(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("app");
    }
}

/// <summary>
/// The tokens that the callbacks of the scenario <c>identity-users</c> got. Each callback throws an
/// exception with the token in its message, its inner exception and its data, as a mailer can.
/// </summary>
public sealed class HostIdentityTokens
{
    /// <summary>Every token a callback got.</summary>
    public ConcurrentQueue<string> Tokens { get; } = new();

    /// <summary>The scenario: Identity over <see cref="HostIdentityDbContext"/> and the user types <c>customer</c> and <c>partner</c>.</summary>
    public static void Add(IServiceCollection services, AdminKitBuilder adminKit, string connectionString)
    {
        var tokens = new HostIdentityTokens();
        services.AddSingleton(tokens);
        services.AddDbContext<HostIdentityDbContext>(o => o.UseNpgsql(connectionString));
        services.AddIdentityCore<HostUser>().AddEntityFrameworkStores<HostIdentityDbContext>().AddDefaultTokenProviders();
        adminKit
            .AddIdentityUsers<HostUser>("customer", u => u.Kind == "customer", o =>
            {
                o.Type.DisplayName = "Customers";
                o.CreatedAt = u => u.CreatedAt;
                o.LastSignInAt = u => u.LastSignInAt;
                o.SendEmailChangeConfirmation = (c, _) => tokens.Fail(c.Token);
                o.NotifyOldEmail = (_, _) => Task.CompletedTask;
                o.SendPasswordReset = (c, _) => tokens.Fail(c.Token);
            })
            .AddIdentityUsers<HostUser>("partner", u => u.Kind == "partner", o => o.Type.DisplayName = "Partners");
    }

    private Task Fail(string token)
    {
        Tokens.Enqueue(token);
        var link = "https://example.com/confirm?token=" + Uri.EscapeDataString(token);
        var ex = new InvalidOperationException("The mail to " + link + " failed.", new HttpRequestException(link));
        ex.Data["link"] = link;
        throw ex;
    }
}
