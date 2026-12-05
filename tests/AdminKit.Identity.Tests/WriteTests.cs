using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>
/// The writes on a real EF Core Identity store on PostgreSQL: profile edit, change email, password
/// reset, block and unblock, the filter of the type in every write (cross-type IDOR), a filter over
/// a navigation, and cancellation (docs/plans/identity.md, sections 7, 8, 11).
/// </summary>
[Collection(PostgresDatabases.Name)]
public sealed class WriteTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Reason = "ticket 1";

    private readonly Recorder _calls = new();
    private string _cs = string.Empty;
    private IdentityHost _host = null!;

    public async Task InitializeAsync()
    {
        _cs = await postgres.CreateDatabaseAsync();
        _host = Host();
        await _host.SeedAsync<AppDbContext>(Seed.Users);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_host_starts_with_every_capability()
    {
        Assert.Empty(_host.StartErrors());
        await Task.CompletedTask;
    }

    // Profile edit.

    [Fact]
    public async Task A_profile_edit_of_two_fields_saves_once()
    {
        var before = _host.Saves.Count;

        var result = await EditAsync("customer", "c1", new() { ["country"] = "fr", ["score"] = 9L });

        Assert.True(result.Succeeded);
        Assert.Equal(before + 1, _host.Saves.Count);
        var alice = await ReadAsync("c1");
        Assert.Equal(("fr", 9), (alice.Country, alice.Score));
    }

    [Fact]
    public async Task A_user_name_change_updates_the_stamp_and_the_normalized_name()
    {
        var before = await ReadAsync("c1");

        var result = await EditAsync("customer", "c1", new() { ["user_name"] = "alice2" });

        Assert.True(result.Succeeded);
        var after = await ReadAsync("c1");
        Assert.Equal(("alice2", "ALICE2"), (after.UserName, after.NormalizedUserName));
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.NotEqual(before.ConcurrencyStamp, after.ConcurrencyStamp);
    }

    [Fact]
    public async Task A_field_change_without_a_user_name_keeps_the_stamp()
    {
        var before = await ReadAsync("c1");

        Assert.True((await EditAsync("customer", "c1", new() { ["country"] = "fr" })).Succeeded);

        Assert.Equal(before.SecurityStamp, (await ReadAsync("c1")).SecurityStamp);
    }

    [Fact]
    public async Task A_duplicate_user_name_is_invalid_on_the_field()
    {
        var result = await EditAsync("customer", "c1", new() { ["user_name"] = "bob" });

        Assert.Equal(AdminUserError.Invalid, result.Error);
        Assert.Equal("identity.user_name.duplicate", result.FieldErrors["user_name"]);
        Assert.Equal("alice", (await ReadAsync("c1")).UserName);
    }

    [Fact]
    public async Task A_user_name_with_a_character_that_is_not_allowed_is_invalid_on_the_field()
    {
        var result = await EditAsync("customer", "c1", new() { ["user_name"] = "al ice" });

        Assert.Equal(AdminUserError.Invalid, result.Error);
        Assert.Equal("identity.user_name.invalid", result.FieldErrors["user_name"]);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_and_saves_nothing()
    {
        var before = _host.Saves.Count;

        var result = await EditAsync("customer", "c1", new() { ["country"] = "fr" }, version: "stale");

        Assert.Equal(AdminUserError.Conflict, result.Error);
        Assert.Equal(before, _host.Saves.Count);
        Assert.Equal("de", (await ReadAsync("c1")).Country);
    }

    [Fact]
    public async Task The_current_version_is_accepted()
    {
        var version = (await _host.FindAsync("customer", "c1"))!.Version;

        Assert.True((await EditAsync("customer", "c1", new() { ["country"] = "fr" }, version)).Succeeded);
    }

    [Fact]
    public async Task A_value_that_does_not_fit_the_member_is_invalid_and_saves_nothing()
    {
        var before = _host.Saves.Count;

        var wrongType = await EditAsync("customer", "c1", new() { ["score"] = "nine" });
        var overflow = await EditAsync("customer", "c1", new() { ["score"] = long.MaxValue });
        var nullInt = await EditAsync("customer", "c1", new() { ["score"] = null });

        foreach (var result in new[] { wrongType, overflow, nullInt })
        {
            Assert.Equal(AdminUserError.Invalid, result.Error);
            Assert.Equal("identity.field.type", result.FieldErrors["score"]);
        }

        Assert.Equal(before, _host.Saves.Count);
    }

    [Fact]
    public async Task A_change_of_a_field_that_is_not_editable_is_invalid()
    {
        var result = await EditAsync("customer", "c1", new() { ["phone_number"] = "+15550199", ["missing"] = "x" });

        Assert.Equal(AdminUserError.Invalid, result.Error);
        Assert.Equal("identity.field.not_editable", result.FieldErrors["phone_number"]);
        Assert.Equal("identity.field.not_editable", result.FieldErrors["missing"]);
        Assert.Equal("+15550100", (await ReadAsync("c1")).PhoneNumber);
    }

    [Fact]
    public async Task A_host_editable_phone_number_clears_the_confirmation_and_updates_the_stamp()
    {
        await using var host = Host(customer: o =>
        {
            var phone = o.Type.Fields.Single(f => f.Key == "phone_number");
            o.Type.Fields[o.Type.Fields.IndexOf(phone)] = new AdminUserField { Key = phone.Key, Label = phone.Label, Kind = phone.Kind, MaxLength = phone.MaxLength, Editable = true };
        });
        var before = await ReadAsync("c1");

        var result = await host.WriteAsync<IAdminUserProfileStore>("customer", s => s.UpdateProfileAsync(Change("c1", new() { ["phone_number"] = "+15550199" }), default));

        Assert.True(result.Succeeded);
        var after = await ReadAsync("c1");
        Assert.Equal("+15550199", after.PhoneNumber);
        Assert.False(after.PhoneNumberConfirmed);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
    }

    // Change email.

    [Fact]
    public async Task A_change_email_sends_a_token_that_change_email_accepts_and_changes_nothing_before()
    {
        var scopeServices = false;
        _calls.OnCall = (name, _) => scopeServices |= name == "SendEmailChangeConfirmation"
            && _calls.Confirmations.Last().Services.GetService<UserManager<TestAppUser>>() is not null;

        var result = await EmailAsync("customer", "c1", "alice.new@example.com");

        Assert.True(result.Succeeded);
        var confirmation = Assert.Single(_calls.Confirmations);
        Assert.Equal(("c1", "alice.new@example.com"), (confirmation.User.Id, confirmation.NewEmail));
        Assert.False(string.IsNullOrEmpty(confirmation.Token));
        Assert.True(scopeServices); // The callback gets the services of the scope of the call.
        Assert.Equal("alice@example.com", (await ReadAsync("c1")).Email);

        var notice = Assert.Single(_calls.Notices);
        Assert.Equal(("alice@example.com", "alice.new@example.com"), (notice.OldEmail, notice.NewEmail));
        Assert.DoesNotContain(typeof(AdminIdentityEmailChangeNoticeContext<TestAppUser>).GetProperties(), p => p.Name.Contains("Token", StringComparison.Ordinal));

        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>();
        var alice = (await users.FindByIdAsync("c1"))!;
        Assert.True((await users.ChangeEmailAsync(alice, "alice.new@example.com", confirmation.Token)).Succeeded);
        Assert.Equal("alice.new@example.com", (await ReadAsync("c1")).Email);
    }

    [Theory]
    [InlineData("bob@example.com")] // A customer.
    [InlineData("BOBBY@example.com")] // A partner: the email is unique in the whole table.
    public async Task An_email_in_use_is_a_conflict_without_a_callback(string email)
    {
        await using var host = Host(uniqueEmail: true);

        var result = await host.WriteAsync<IAdminUserEmailStore>("customer", s => s.RequestEmailChangeAsync(new() { UserId = "c1", NewEmail = email, Reason = Reason }, default));

        Assert.Equal(AdminUserError.Conflict, result.Error);
        Assert.Equal("identity.email.in_use", result.Message);
        Assert.Equal(0, _calls.Calls);
    }

    [Fact]
    public async Task Without_require_unique_email_an_email_in_use_is_not_checked()
    {
        // Identity's default: RequireUniqueEmail = false, so the store does not look the address up.
        Assert.True((await EmailAsync("customer", "c1", "bob@example.com")).Succeeded);
        Assert.Single(_calls.Confirmations);
    }

    [Fact]
    public async Task The_current_email_is_a_conflict()
    {
        var result = await EmailAsync("customer", "c1", "ALICE@example.com");

        Assert.Equal((AdminUserError.Conflict, "identity.email.same"), (result.Error, result.Message));
        Assert.Equal(0, _calls.Calls);
    }

    [Fact]
    public async Task Skip_old_email_notice_sends_no_notice()
    {
        await using var host = Host(customer: o => o.SkipOldEmailNotice = true);

        Assert.True((await host.WriteAsync<IAdminUserEmailStore>("customer", s => s.RequestEmailChangeAsync(new() { UserId = "c1", NewEmail = "a2@example.com", Reason = Reason }, default))).Succeeded);

        Assert.Single(_calls.Confirmations);
        Assert.Empty(_calls.Notices);
    }

    [Fact]
    public async Task A_user_without_an_email_gets_no_notice()
    {
        await _host.SeedAsync<AppDbContext>(db => db.Users.Add(Seed.User("c9", "noemail", null)));

        Assert.True((await EmailAsync("customer", "c9", "first@example.com")).Succeeded);

        Assert.Single(_calls.Confirmations);
        Assert.Empty(_calls.Notices);
    }

    // Password reset.

    [Fact]
    public async Task A_password_reset_sends_a_token_that_reset_password_accepts_with_the_confirmed_addresses()
    {
        var result = await ResetAsync("customer", "c1");

        Assert.True(result.Succeeded);
        var reset = Assert.Single(_calls.Resets);
        Assert.Equal(("alice@example.com", "+15550100"), (reset.ConfirmedEmail, reset.ConfirmedPhoneNumber));

        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>();
        Assert.True((await users.ResetPasswordAsync((await users.FindByIdAsync("c1"))!, reset.Token, "New-passw0rd!")).Succeeded);
    }

    [Fact]
    public async Task A_password_reset_gives_only_the_confirmed_address()
    {
        await _host.SeedAsync<AppDbContext>(db =>
        {
            var user = Seed.User("c9", "dora", "dora@example.com");
            user.EmailConfirmed = true;
            user.PhoneNumber = "+15550111"; // Not confirmed.
            db.Users.Add(user);
        });

        Assert.True((await ResetAsync("customer", "c9")).Succeeded);

        var reset = Assert.Single(_calls.Resets);
        Assert.Equal(("dora@example.com", null), (reset.ConfirmedEmail, reset.ConfirmedPhoneNumber));
    }

    [Fact]
    public async Task A_password_reset_without_a_confirmed_address_is_rejected_without_a_callback()
    {
        await _host.SeedAsync<AppDbContext>(db =>
        {
            var user = Seed.User("c9", "erin", "erin@example.com");
            user.PhoneNumber = "+15550112";
            db.Users.Add(user);
        });

        var result = await ResetAsync("customer", "c9");

        Assert.Equal((AdminUserError.Rejected, "identity.reset.no_address"), (result.Error, result.Message));
        Assert.Empty(_calls.Resets);
    }

    // Block and unblock.

    [Fact]
    public async Task A_block_locks_the_user_out_updates_the_stamp_and_reads_back_as_blocked()
    {
        var before = await ReadAsync("c1");
        var saves = _host.Saves.Count;

        var result = await BlockAsync("customer", "c1", true);

        Assert.True(result.Succeeded);
        Assert.Null(result.Message); // Q11: no message on the block result.
        Assert.Equal(saves + 1, _host.Saves.Count);
        var after = await ReadAsync("c1");
        Assert.True(after.LockoutEnabled);
        Assert.True(after.LockoutEnd >= new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.True((await _host.FindAsync("customer", "c1"))!.IsBlocked);
        Assert.Contains("c1", (await _host.SearchAsync("customer", new AdminUserQuery { Blocked = true })).Ids());

        await using var scope = _host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<TestAppUser>>();
        Assert.True(await users.IsLockedOutAsync((await users.FindByIdAsync("c1"))!));
    }

    [Fact]
    public async Task A_block_turns_lockout_on_for_a_user_without_it()
    {
        await _host.SeedAsync<AppDbContext>(db =>
        {
            var user = Seed.User("c9", "frank", "frank@example.com");
            user.LockoutEnabled = false;
            db.Users.Add(user);
        });

        Assert.True((await BlockAsync("customer", "c9", true)).Succeeded);

        Assert.True((await ReadAsync("c9")).LockoutEnabled);
        Assert.True((await _host.FindAsync("customer", "c9"))!.IsBlocked);
    }

    [Fact]
    public async Task A_repeated_block_and_an_unblock_of_a_user_that_is_not_blocked_are_conflicts()
    {
        Assert.Equal(AdminUserError.Conflict, (await BlockAsync("customer", "c2", true)).Error);
        Assert.Equal(AdminUserError.Conflict, (await BlockAsync("customer", "c1", false)).Error);
        Assert.Empty(_calls.Blocks);
    }

    [Fact]
    public async Task An_unblock_resets_the_lockout_and_the_failed_count_and_keeps_lockout_on()
    {
        await _host.SeedAsync<AppDbContext>(db =>
        {
            var user = Seed.User("c9", "gina", "gina@example.com");
            user.LockoutEnd = DateTimeOffset.MaxValue;
            user.AccessFailedCount = 4;
            db.Users.Add(user);
        });
        var before = await ReadAsync("c9");

        Assert.True((await BlockAsync("customer", "c9", false)).Succeeded);

        var after = await ReadAsync("c9");
        Assert.Null(after.LockoutEnd);
        Assert.Equal(0, after.AccessFailedCount);
        Assert.True(after.LockoutEnabled);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.False((await _host.FindAsync("customer", "c9"))!.IsBlocked);
    }

    [Fact]
    public async Task A_short_lockout_is_not_a_block()
    {
        // carol (c3) has a lockout after failed sign-ins: not blocked, so an unblock is a conflict and a block works.
        Assert.Equal(AdminUserError.Conflict, (await BlockAsync("customer", "c3", false)).Error);
        Assert.True((await BlockAsync("customer", "c3", true)).Succeeded);
    }

    [Fact]
    public async Task On_block_changed_runs_after_the_save()
    {
        bool? savedBlocked = null;
        _calls.OnCall = (name, _) =>
        {
            if (name == "OnBlockChanged")
            {
                savedBlocked = ReadAsync("c1").GetAwaiter().GetResult().LockoutEnd is not null;
            }
        };

        Assert.True((await BlockAsync("customer", "c1", true)).Succeeded);
        Assert.True((await BlockAsync("customer", "c1", false)).Succeeded);

        Assert.Equal([true, false], _calls.Blocks.Select(b => b.Blocked));
        Assert.False(savedBlocked); // The last call saw the unblock saved.
    }

    [Fact]
    public async Task A_throw_in_on_block_changed_leaves_the_block_saved()
    {
        _calls.OnCall = (_, _) => throw new InvalidOperationException("revoke failed");

        var ex = await Assert.ThrowsAsync<AdminIdentityCallbackException>(() => BlockAsync("customer", "c1", true));

        Assert.Equal("OnBlockChanged", ex.CallbackName);
        Assert.True((await _host.FindAsync("customer", "c1"))!.IsBlocked);
        Assert.Equal(AdminUserError.Conflict, (await BlockAsync("customer", "c1", true)).Error);
    }

    // Cross-type IDOR: every write of a partner ID through the customer type.

    [Fact]
    public async Task Every_write_of_a_partner_id_through_the_customer_type_is_not_found_and_changes_nothing()
    {
        var before = await ReadAsync("p1");
        var saves = _host.Saves.Count;

        var results = new[]
        {
            await EditAsync("customer", "p1", new() { ["country"] = "fr" }),
            await EmailAsync("customer", "p1", "new.partner@example.com"),
            await ResetAsync("customer", "p1"),
            await BlockAsync("customer", "p1", true),
            await BlockAsync("customer", "p1", false),
        };

        Assert.All(results, r => Assert.Equal(AdminUserError.NotFound, r.Error));
        Assert.Equal(saves, _host.Saves.Count);
        Assert.Equal(0, _calls.Calls);
        var after = await ReadAsync("p1");
        Assert.Equal(
            (before.UserName, before.Email, before.Country, before.LockoutEnd, before.SecurityStamp, before.ConcurrencyStamp),
            (after.UserName, after.Email, after.Country, after.LockoutEnd, after.SecurityStamp, after.ConcurrencyStamp));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("")]
    public async Task A_write_of_an_unknown_id_is_not_found(string id)
    {
        Assert.Equal(AdminUserError.NotFound, (await BlockAsync("customer", id, true)).Error);
    }

    // A filter over a navigation (roles): the navigation is not loaded on the tracked entity.

    [Fact]
    public async Task Every_write_through_a_role_filter_succeeds()
    {
        await using var host = Host(rolePartners: true);

        Assert.True((await host.WriteAsync<IAdminUserProfileStore>("partner", s => s.UpdateProfileAsync(Change("p1", new() { ["user_name"] = "alina2" }), default))).Succeeded);
        Assert.True((await host.WriteAsync<IAdminUserEmailStore>("partner", s => s.RequestEmailChangeAsync(new() { UserId = "p1", NewEmail = "alina2@example.com", Reason = Reason }, default))).Succeeded);
        await host.SeedAsync<AppDbContext>(db => db.Users.Single(u => u.Id == "p1").EmailConfirmed = true);
        Assert.True((await host.WriteAsync<IAdminUserPasswordStore>("partner", s => s.SendPasswordResetAsync(new() { UserId = "p1", Reason = Reason }, default))).Succeeded);
        Assert.True((await host.WriteAsync<IAdminUserBlockStore>("partner", s => s.SetBlockedAsync(new() { UserId = "p1", Blocked = true, Reason = Reason }, default))).Succeeded);
        Assert.True((await host.WriteAsync<IAdminUserBlockStore>("partner", s => s.SetBlockedAsync(new() { UserId = "p1", Blocked = false, Reason = Reason }, default))).Succeeded);

        Assert.Equal(AdminUserError.NotFound, (await host.WriteAsync<IAdminUserBlockStore>("partner", s => s.SetBlockedAsync(new() { UserId = "c1", Blocked = true, Reason = Reason }, default))).Error);
        Assert.Equal("alina2", (await ReadAsync("p1")).UserName);
    }

    // Cancellation.

    [Fact]
    public async Task A_cancelled_token_saves_nothing_and_calls_no_callback()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var saves = _host.Saves.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WriteAsync<IAdminUserProfileStore>("customer", s => s.UpdateProfileAsync(Change("c1", new() { ["country"] = "fr" }), cancelled.Token)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WriteAsync<IAdminUserBlockStore>("customer", s => s.SetBlockedAsync(new() { UserId = "c1", Blocked = true, Reason = Reason }, cancelled.Token)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WriteAsync<IAdminUserEmailStore>("customer", s => s.RequestEmailChangeAsync(new() { UserId = "c1", NewEmail = "x@example.com", Reason = Reason }, cancelled.Token)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WriteAsync<IAdminUserPasswordStore>("customer", s => s.SendPasswordResetAsync(new() { UserId = "c1", Reason = Reason }, cancelled.Token)));

        Assert.Equal(saves, _host.Saves.Count);
        Assert.Equal(0, _calls.Calls);
    }

    [Fact]
    public async Task A_cancel_in_a_callback_goes_out_as_operation_canceled()
    {
        using var cts = new CancellationTokenSource();
        _calls.OnCall = (_, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
        };

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.WriteAsync<IAdminUserPasswordStore>("customer", s => s.SendPasswordResetAsync(new() { UserId = "c1", Reason = Reason }, cts.Token)));

        Assert.IsNotType<AdminIdentityCallbackException>(ex);
    }

    private IdentityHost Host(Action<AdminIdentityUserOptions<TestAppUser>>? customer = null, bool rolePartners = false, bool uniqueEmail = false) =>
        IdentityHost.Create<TestAppUser, IdentityRole, AppDbContext>(_cs, identity: o => o.User.RequireUniqueEmail = uniqueEmail, users: b =>
        {
            b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o =>
            {
                Customers(o);
                customer?.Invoke(o);
            });
            if (rolePartners)
            {
                b.AddIdentityUsers<TestAppUser>("partner", u => u.UserRoles.Any(r => r.RoleId == Seed.PartnerRoleId), Partners);
            }
            else
            {
                b.AddIdentityUsers<TestAppUser>("partner", u => u.Kind == "partner", Partners);
            }
        });

    private void Customers(AdminIdentityUserOptions<TestAppUser> o)
    {
        o.Type.DisplayName = "Customers";
        o.Type.Fields.Add(new AdminUserField
        {
            Key = "country",
            Label = "Country",
            Kind = AdminUserFieldKind.Choice,
            Editable = true,
            Choices = [new("de", "Germany"), new("fr", "France")],
        });
        o.Type.Fields.Add(new AdminUserField { Key = "score", Label = "Score", Kind = AdminUserFieldKind.WholeNumber, Editable = true });
        o.MapField("country", u => u.Country).MapField("score", u => u.Score);
        _calls.Attach(o);
    }

    private void Partners(AdminIdentityUserOptions<TestAppUser> o)
    {
        o.Type.DisplayName = "Partners";
        _calls.Attach(o);
    }

    private Task<TestAppUser> ReadAsync(string id) => _host.ReadAsync<TestAppUser, AppDbContext>(id);

    private static AdminUserProfileChange Change(string id, Dictionary<string, object?> changes, string? version = null) =>
        new() { UserId = id, Changes = changes, Version = version, Reason = Reason };

    private Task<AdminUserResult> EditAsync(string key, string id, Dictionary<string, object?> changes, string? version = null) =>
        _host.WriteAsync<IAdminUserProfileStore>(key, s => s.UpdateProfileAsync(Change(id, changes, version), default));

    private Task<AdminUserResult> EmailAsync(string key, string id, string email) =>
        _host.WriteAsync<IAdminUserEmailStore>(key, s => s.RequestEmailChangeAsync(new() { UserId = id, NewEmail = email, Reason = Reason }, default));

    private Task<AdminUserResult> ResetAsync(string key, string id) =>
        _host.WriteAsync<IAdminUserPasswordStore>(key, s => s.SendPasswordResetAsync(new() { UserId = id, Reason = Reason }, default));

    private Task<AdminUserResult> BlockAsync(string key, string id, bool blocked) =>
        _host.WriteAsync<IAdminUserBlockStore>(key, s => s.SetBlockedAsync(new() { UserId = id, Blocked = blocked, Reason = Reason }, default));
}
