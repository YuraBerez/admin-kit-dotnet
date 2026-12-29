using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace AdminKit.Sample;

/// <summary>A member of the sample application: a user in ASP.NET Core Identity.</summary>
public sealed class Member : IdentityUser
{
    /// <summary>The country code, for example <c>de</c>.</summary>
    public string? Country { get; set; }

    /// <summary>When the member signed up.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The Identity tables of the members, in their own schema <c>members</c>.</summary>
public sealed class MemberDbContext(DbContextOptions<MemberDbContext> options) : IdentityDbContext<Member>(options)
{
    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("members");
    }
}

/// <summary>
/// The mailer of the sample. A real application sends the links by email. The sample only logs
/// that it sent a message: never log the token or a link that holds it.
/// </summary>
public sealed partial class SampleMailer(ILogger<SampleMailer> logger)
{
    /// <summary>Sends the confirmation link of an email change to the new address.</summary>
    public Task SendEmailChangeAsync(Member member, string newEmail, string token, CancellationToken cancellationToken)
    {
        // A real mailer builds the link, for example https://example.com/confirm-email?userId=...&token=..., and sends it to newEmail.
        _ = token;
        LogSent(logger, "email change confirmation", member.Id);
        return Task.CompletedTask;
    }

    /// <summary>Tells the old address that an email change was requested.</summary>
    public Task SendEmailChangeNoticeAsync(Member member, CancellationToken cancellationToken)
    {
        LogSent(logger, "email change notice", member.Id);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Sends the password reset link, only to a confirmed address: the confirmed email, else the
    /// confirmed phone number. Never to <c>member.Email</c> or <c>member.PhoneNumber</c>, which can
    /// be unconfirmed. AdminKit calls the sender only when one of the two is set.
    /// </summary>
    public Task SendPasswordResetAsync(Member member, string? confirmedEmail, string? confirmedPhoneNumber, string token, CancellationToken cancellationToken)
    {
        _ = token;
        if (confirmedEmail is not null)
        {
            // A real mailer sends the link with the token to confirmedEmail.
            LogSent(logger, "password reset email", member.Id);
        }
        else if (confirmedPhoneNumber is not null)
        {
            // A real sender sends the link with the token by text message to confirmedPhoneNumber.
            LogSent(logger, "password reset text message", member.Id);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Sample mailer: sent the {Message} to member {MemberId}.")]
    private static partial void LogSent(ILogger logger, string message, string memberId);
}

/// <summary>Creates the member tables and seeds the sample members.</summary>
internal static class MemberData
{
    /// <summary>
    /// Creates the Identity tables when they are missing, and adds the members when there are none.
    /// A real application uses EF Core migrations for its Identity tables.
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, bool seed, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MemberDbContext>();
        var exists = await db.Database
            .SqlQueryRaw<string>("""SELECT coalesce(to_regclass('members."AspNetUsers"')::text, '') AS "Value" """)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        if (exists.Length == 0)
        {
            await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA IF NOT EXISTS members;", cancellationToken).ConfigureAwait(false);
            await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!seed || await db.Users.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<Member>>();
        var now = DateTimeOffset.UtcNow;
        Member[] members =
        [
            new() { UserName = "jordan", Email = "jordan@example.com", EmailConfirmed = true, Country = "de", CreatedAt = now.AddDays(-30) },
            new() { UserName = "casey", Email = "casey@example.com", Country = "fr", CreatedAt = now.AddDays(-2) },
            new() { UserName = "kai", Email = "kai@example.com", EmailConfirmed = true, Country = "de", CreatedAt = now.AddDays(-50) },
            new() { UserName = "lou", Email = "lou@example.com", EmailConfirmed = true, Country = "fr", CreatedAt = now.AddDays(-26) },
            new() { UserName = "noa", Email = "noa@example.com", EmailConfirmed = true, Country = "de", CreatedAt = now.AddDays(-11) },
            new() { UserName = "sasha", Email = "sasha@example.com", Country = "fr", CreatedAt = now.AddDays(-6) },
            new() { UserName = "robin.m", Email = "robin.m@example.com", EmailConfirmed = true, Country = "de", CreatedAt = now.AddDays(-4) },
            new() { UserName = "eden", Email = "eden@example.com", EmailConfirmed = true, Country = "fr", CreatedAt = now.AddDays(-1) },
        ];
        foreach (var member in members)
        {
            var result = await users.CreateAsync(member).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException("The sample member could not be created: " + string.Join(", ", result.Errors.Select(e => e.Code)));
            }
        }
    }
}
