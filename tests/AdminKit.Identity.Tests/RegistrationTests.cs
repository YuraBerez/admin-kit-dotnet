using System.Linq.Expressions;
using AdminKit.Identity.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Identity.Tests;

/// <summary>The registration and the start checks I1 to I12 (docs/plans/identity.md, section 10). No database is needed.</summary>
public sealed class RegistrationTests
{
    private const string Cs = "Host=localhost";

    private static readonly Expression<Func<TestAppUser, bool>> IsCustomer = u => u.Kind == "customer";

    [Fact]
    public void I1_a_null_filter_throws()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => Ef(b => b.AddIdentityUsers<TestAppUser>("customer", null!, o => o.Type.DisplayName = "Customers")));
        Assert.Equal("filter", ex.ParamName);
    }

    [Fact]
    public void I2_a_null_configure_throws()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => Ef(b => b.AddIdentityUsers("customer", IsCustomer, null!)));
        Assert.Equal("configure", ex.ParamName);
    }

    [Fact]
    public void I3_a_mapping_of_an_unknown_field_fails()
    {
        var ex = Fails(o => o.MapField("country", u => u.Country));
        Assert.Contains("MapField(\"country\"): Type.Fields has no field with this key", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I3_a_field_mapped_twice_fails()
    {
        var ex = Fails(o =>
        {
            o.Type.Fields.Add(Text("country"));
            o.MapField("country", u => u.Country).MapField("country", u => u.Country);
        });
        Assert.Contains("MapField(\"country\") is called twice", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I3_a_custom_field_without_a_mapping_fails()
    {
        var ex = Fails(o => o.Type.Fields.Add(Text("country")));
        Assert.Contains("The field 'country' has no mapping", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I4_a_mapping_that_is_not_a_plain_member_fails()
    {
        var ex = Fails(o =>
        {
            o.Type.Fields.Add(Text("country"));
            o.MapField("country", u => u.Country!.ToUpperInvariant());
        });
        Assert.Contains("The field 'country': the mapping must be a plain member access", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I4_an_editable_field_without_a_public_setter_fails()
    {
        var ex = Fails(o =>
        {
            o.Type.Fields.Add(Text("code", editable: true));
            o.MapField("code", u => u.Code);
        });
        Assert.Contains("The field 'code' is editable, but Code has no public setter", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I4_a_read_only_field_without_a_setter_is_allowed()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            Blockless(o);
            o.Type.Fields.Add(Text("code"));
            o.MapField("code", u => u.Code);
        }));
        Assert.Empty(host.StartErrors());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void I4_a_sortable_or_filterable_field_on_a_computed_property_fails(bool sortable, bool filterable)
    {
        var ex = Fails(o =>
        {
            o.Type.Fields.Add(new AdminUserField { Key = "full_name", Label = "Full name", Kind = AdminUserFieldKind.Text, Sortable = sortable, Filterable = filterable });
            o.MapField("full_name", u => u.FullName);
        });
        Assert.Contains("The field 'full_name' is sortable or filterable, but FullName is a computed property", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_computed_display_name_is_not_the_sort_key()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            o.DisplayName = u => u.FullName;
        }));
        Assert.Null(Settings(host).DisplayNameSort);
    }

    [Fact]
    public void A_stored_display_name_is_the_sort_key()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            o.DisplayName = u => u.Email;
        }));
        Assert.NotNull(Settings(host).DisplayNameSort);
    }

    [Fact]
    public void I5_a_member_type_that_does_not_fit_the_kind_fails()
    {
        var ex = Fails(o =>
        {
            o.Type.Fields.Add(Text("score"));
            o.MapField("score", u => u.Score);
        });
        Assert.Contains("The field 'score': Score is a Int32, which does not fit the kind Text", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I6_change_email_without_the_sender_fails()
    {
        var ex = Fails(o => o.Type.Capabilities = AdminUserCapabilities.ChangeEmail);
        Assert.Contains("Type.Capabilities has ChangeEmail, but SendEmailChangeConfirmation is not set", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I6_reset_password_without_the_sender_fails()
    {
        var ex = Fails(o => o.Type.Capabilities = AdminUserCapabilities.ResetPassword);
        Assert.Contains("Type.Capabilities has ResetPassword, but SendPasswordReset is not set", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I7_notifies_old_email_set_by_hand_fails()
    {
        var ex = Fails(o => o.Type.NotifiesOldEmail = true);
        Assert.Contains("Type.NotifiesOldEmail is set by hand", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I8_no_user_manager_fails_the_start()
    {
        using var host = IdentityHost.Create(Cs, _ => { }, b => b.AddIdentityUsers("customer", IsCustomer, Blockless));
        Assert.Contains(host.StartErrors(), e => e.Contains("UserManager<TestAppUser> is not registered", StringComparison.Ordinal));
    }

    [Fact]
    public void I8_a_store_that_is_not_queryable_fails_the_start()
    {
        using var host = Memory<MemoryUserStore>(b => b.AddIdentityUsers("customer", IsCustomer, Blockless));
        Assert.Contains(host.StartErrors(), e => e.Contains("does not implement IQueryableUserStore", StringComparison.Ordinal));
    }

    [Fact]
    public void I9_reset_password_without_token_providers_fails_the_start()
    {
        using var host = Ef(
            b => b.AddIdentityUsers("customer", IsCustomer, o => o.SendPasswordReset = (_, _) => Task.CompletedTask),
            tokenProviders: false);
        var errors = host.StartErrors();
        Assert.Contains(errors, e => e.Contains("ResetPassword needs the token provider 'Default'", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Contains("ChangeEmail needs", StringComparison.Ordinal));
    }

    [Fact]
    public void I9_change_email_without_token_providers_fails_the_start()
    {
        using var host = Ef(
            b => b.AddIdentityUsers("customer", IsCustomer, o =>
            {
                o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask;
                o.SkipOldEmailNotice = true;
            }),
            tokenProviders: false);
        Assert.Contains(host.StartErrors(), e => e.Contains("ChangeEmail needs the token provider 'Default'", StringComparison.Ordinal));
    }

    [Fact]
    public void I9_token_providers_registered_start()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask;
            o.NotifyOldEmail = (_, _) => Task.CompletedTask;
            o.SendPasswordReset = (_, _) => Task.CompletedTask;
        }));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void I10_change_email_without_the_old_address_notice_fails()
    {
        var ex = Fails(o => o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask);
        Assert.Contains("ChangeEmail is on without NotifyOldEmail", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I10_skip_old_email_notice_turns_change_email_on_without_the_notice()
    {
        AdminUserTypeOptions? type = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            type = o.Type;
            o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask;
            o.SkipOldEmailNotice = true;
        }));
        Assert.True(Settings(host).Wanted.HasFlag(AdminUserCapabilities.ChangeEmail));
        Assert.False(type!.NotifiesOldEmail);
    }

    [Fact]
    public void Notify_old_email_sets_notifies_old_email()
    {
        AdminUserTypeOptions? type = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            type = o.Type;
            o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask;
            o.NotifyOldEmail = (_, _) => Task.CompletedTask;
        }));
        Assert.True(type!.NotifiesOldEmail);
        Assert.True(Settings(host).Wanted.HasFlag(AdminUserCapabilities.ChangeEmail));
    }

    [Fact]
    public void Without_the_senders_there_is_no_change_email_or_reset_password()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o => o.Type.DisplayName = "Customers"));
        Assert.Equal(AdminUserCapabilities.EditProfile | AdminUserCapabilities.Block, Settings(host).Wanted);
    }

    [Fact]
    public void Type_capabilities_mask_the_wanted_capabilities()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.Capabilities = AdminUserCapabilities.EditProfile;
            o.SendPasswordReset = (_, _) => Task.CompletedTask;
        }));
        Assert.Equal(AdminUserCapabilities.EditProfile, Settings(host).Wanted);
    }

    [Fact]
    public void Without_the_senders_the_type_offers_edit_profile_and_block()
    {
        AdminUserTypeOptions? type = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            type = o.Type;
            o.Type.DisplayName = "Customers";
        }));
        Assert.Equal(AdminUserCapabilities.EditProfile | AdminUserCapabilities.Block, type!.Capabilities);
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void With_every_sender_the_type_offers_every_capability()
    {
        AdminUserTypeOptions? type = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            type = o.Type;
            o.Type.DisplayName = "Customers";
            o.SendEmailChangeConfirmation = (_, _) => Task.CompletedTask;
            o.NotifyOldEmail = (_, _) => Task.CompletedTask;
            o.SendPasswordReset = (_, _) => Task.CompletedTask;
        }));
        Assert.Equal(AdminUserCapabilities.EditProfile | AdminUserCapabilities.ChangeEmail | AdminUserCapabilities.ResetPassword | AdminUserCapabilities.Block, type!.Capabilities);
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void The_registration_sets_the_identity_strings_before_configure()
    {
        AdminUserTypeOptions? type = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            type = o.Type;
            o.Type.DisplayName = "Customers";
        }));
        Assert.Equal(typeof(AdminIdentityStrings), typeof(AdminUserTypeOptions).GetProperty("Strings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(type));
        Assert.Equal("identity.field.user_name", type!.Fields.Single(f => f.Key == "user_name").Label);
    }

    [Fact]
    public void I11_a_store_without_lockout_fails_the_start_with_block_on()
    {
        using var host = Memory<StampOnlyUserStore>(b => b.AddIdentityUsers("customer", IsCustomer, o => o.Type.DisplayName = "Customers"));
        Assert.Contains(host.StartErrors(), e => e.Contains("Block needs an Identity user store with lockout and security stamps", StringComparison.Ordinal)
            && e.Contains("o.Type.Capabilities", StringComparison.Ordinal));
    }

    [Fact]
    public void I11_a_store_without_security_stamps_fails_the_start_with_block_on()
    {
        using var host = Memory<LockoutOnlyUserStore>(b => b.AddIdentityUsers("customer", IsCustomer, o => o.Type.DisplayName = "Customers"));
        Assert.Contains(host.StartErrors(), e => e.Contains("Block needs an Identity user store", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Email")]
    [InlineData("EmailConfirmed")]
    [InlineData("NormalizedEmail")]
    [InlineData("PhoneNumberConfirmed")]
    [InlineData("PasswordHash")]
    [InlineData("SecurityStamp")]
    [InlineData("ConcurrencyStamp")]
    [InlineData("TwoFactorEnabled")]
    [InlineData("LockoutEnabled")]
    [InlineData("LockoutEnd")]
    [InlineData("AccessFailedCount")]
    [InlineData("NormalizedUserName")]
    [InlineData("Id")]
    public void I4_an_editable_field_on_an_account_security_member_fails(string member)
    {
        var user = System.Linq.Expressions.Expression.Parameter(typeof(TestAppUser), "u");
        var property = typeof(TestAppUser).GetProperty(member)!;
        var mapping = System.Linq.Expressions.Expression.Lambda(System.Linq.Expressions.Expression.Property(user, property), user);
        var kind = property.PropertyType == typeof(bool) ? AdminUserFieldKind.Boolean
            : property.PropertyType == typeof(int) ? AdminUserFieldKind.WholeNumber
            : property.PropertyType == typeof(DateTimeOffset?) ? AdminUserFieldKind.DateTime
            : AdminUserFieldKind.Text;

        var ex = Fails(o =>
        {
            o.Type.Fields.Add(new AdminUserField { Key = "security", Label = "Security", Kind = kind, Editable = true });
            typeof(AdminIdentityUserOptions<TestAppUser>).GetMethod(nameof(o.MapField))!.MakeGenericMethod(property.PropertyType).Invoke(o, ["security", mapping]);
        });

        Assert.Contains($"The field 'security' is editable, but {member} is an account-security member", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("phone_number_confirmed")]
    [InlineData("two_factor_enabled")]
    [InlineData("lockout_end")]
    [InlineData("access_failed_count")]
    public void I4_an_editable_replacement_of_a_built_in_security_field_fails(string key)
    {
        var ex = Fails(o =>
        {
            var field = o.Type.Fields.Single(f => f.Key == key);
            o.Type.Fields[o.Type.Fields.IndexOf(field)] = new AdminUserField { Key = key, Label = field.Label, Kind = field.Kind, Editable = true };
        });

        Assert.Contains($"The field '{key}' is editable, but", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_editable_user_name_and_phone_number_start()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            var phone = o.Type.Fields.Single(f => f.Key == "phone_number");
            o.Type.Fields[o.Type.Fields.IndexOf(phone)] = new AdminUserField { Key = phone.Key, Label = phone.Label, Kind = phone.Kind, Editable = true };
        }));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void The_start_checks_do_not_build_user_manager_or_data_protection()
    {
        // UserManager builds the token providers, and AdminKit's Data Protection setup reads
        // AdminKitOptions, which the start checks validate: building it there recursed until the
        // process crashed. A Data Protection provider that throws shows that the checks never reach it.
        using var host = IdentityHost.Create(
            Cs,
            s => s.AddIdentityCore<TestAppUser>().AddRoles<IdentityRole>().AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders().Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(Cs)),
            b => b.AddIdentityUsers("customer", IsCustomer, o =>
            {
                o.Type.DisplayName = "Customers";
                o.SendPasswordReset = (_, _) => Task.CompletedTask;
            }),
            last: s => s.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(_ => throw new InvalidOperationException("Data Protection was resolved.")));

        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public async Task A_user_name_edit_on_a_store_without_security_stamps_uses_update_and_does_not_throw()
    {
        await using var host = IdentityHost.Create(
            Cs,
            s => s.AddSingleton<MemoryUsers>().AddIdentityCore<TestAppUser>().AddUserStore<LockoutOnlyUserStore>(),
            b => b.AddIdentityUsers("customer", IsCustomer, Blockless));
        host.Services.GetRequiredService<MemoryUsers>().Users.Add(Seed.User("c1", "alice", "alice@example.com"));

        var result = await host.WriteAsync<IAdminUserProfileStore>("customer", s => s.UpdateProfileAsync(
            new AdminUserProfileChange { UserId = "c1", Changes = new Dictionary<string, object?> { ["user_name"] = "alice2" } }, default));

        Assert.True(result.Succeeded);
        var user = host.Services.GetRequiredService<MemoryUsers>().Users.Single();
        Assert.Equal(("alice2", "ALICE2"), (user.UserName, user.NormalizedUserName));
    }

    [Theory]
    [InlineData(typeof(StampOnlyUserStore))]
    [InlineData(typeof(LockoutOnlyUserStore))]
    public void I11_block_turned_off_starts(Type storeType)
    {
        using var host = IdentityHost.Create(
            Cs,
            s => s.AddSingleton<MemoryUsers>().AddIdentityCore<TestAppUser>().Services.AddScoped(typeof(IUserStore<TestAppUser>), storeType),
            b => b.AddIdentityUsers("customer", IsCustomer, Blockless));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void I12_a_filter_on_an_editable_member_fails()
    {
        var ex = Fails(
            o =>
            {
                o.Type.Fields.Add(Text("kind", editable: true));
                o.MapField("kind", u => u.Kind);
            },
            u => u.Kind == "customer");
        Assert.Contains("The filter reads Kind, which the store writes", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I12_a_filter_on_the_lockout_end_fails()
    {
        var ex = Fails(o => o.Type.DisplayName = "Customers", u => u.LockoutEnd == null);
        Assert.Contains("The filter reads LockoutEnd", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I12_a_filter_on_the_user_name_fails()
    {
        var ex = Fails(o => o.Type.DisplayName = "Customers", u => u.UserName != null);
        Assert.Contains("The filter reads UserName", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I12_a_filter_through_ef_property_on_a_written_member_fails()
    {
        var ex = Fails(o => o.Type.DisplayName = "Customers", u => EF.Property<string>(u, "UserName") == "x");
        Assert.Contains("The filter reads UserName", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I12_a_filter_through_ef_property_with_a_computed_name_fails()
    {
        var name = string.Concat("User", "Name");
        var ex = Fails(o => o.Type.DisplayName = "Customers", u => EF.Property<string>(u, name) == "x");
        Assert.Contains("EF.Property with a name that is not a constant", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void I12_a_filter_through_ef_property_on_a_read_only_member_starts()
    {
        using var host = Ef(b => b.AddIdentityUsers<TestAppUser>("customer", u => EF.Property<string>(u, "Kind") == "customer", o => o.Type.DisplayName = "Customers"));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void I12_a_filter_on_a_read_only_member_starts()
    {
        using var host = Ef(b => b.AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o =>
        {
            o.Type.DisplayName = "Customers";
            o.Type.Fields.Add(Text("kind"));
            o.MapField("kind", u => u.Kind);
        }));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void I12_a_filter_over_a_navigation_starts()
    {
        using var host = Ef(b => b.AddIdentityUsers<TestAppUser>("partner", u => u.UserRoles.Any(r => r.RoleId == Seed.PartnerRoleId), o => o.Type.DisplayName = "Partners"));
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void Every_rule_that_fails_is_in_one_message()
    {
        var ex = Fails(o =>
        {
            o.Type.NotifiesOldEmail = true;
            o.Type.Fields.Add(Text("country"));
        });
        Assert.Contains("NotifiesOldEmail", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'country' has no mapping", ex.Message, StringComparison.Ordinal);
        Assert.StartsWith("AddIdentityUsers<TestAppUser>(\"customer\"):", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_configure_that_throws_is_wrapped_by_add_user_store()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Ef(b => b.AddIdentityUsers<TestAppUser>("customer", IsCustomer, _ => throw new FormatException("boom"))));
        Assert.IsType<FormatException>(ex.InnerException);
    }

    [Fact]
    public void The_built_in_fields_are_added_before_configure()
    {
        IReadOnlyList<AdminUserField>? fields = null;
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o => fields = [.. o.Type.Fields]));
        Assert.Equal(["user_name", "phone_number", "phone_number_confirmed", "two_factor_enabled", "lockout_end", "access_failed_count"], fields!.Select(f => f.Key));
        Assert.True(fields!.Single(f => f.Key == "user_name").Editable);
        Assert.All(fields!.Where(f => f.Key != "user_name"), f => Assert.False(f.Editable));
    }

    [Fact]
    public void Configure_can_remove_a_built_in_field()
    {
        using var host = Ef(b => b.AddIdentityUsers("customer", IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            var phone = o.Type.Fields.Single(f => f.Key == "phone_number");
            o.Type.Fields.Remove(phone);
        }));
        Assert.DoesNotContain(Settings(host).Fields, f => f.Field.Key == "phone_number");
        Assert.Empty(host.StartErrors());
    }

    [Fact]
    public void Two_types_over_one_user_class_start()
    {
        using var host = Ef(b => b
            .AddIdentityUsers<TestAppUser>("customer", u => u.Kind == "customer", o => o.Type.DisplayName = "Customers")
            .AddIdentityUsers<TestAppUser>("partner", u => u.Kind == "partner", o => o.Type.DisplayName = "Partners"));
        Assert.Empty(host.StartErrors());
        Assert.Equal("partner", host.Services.GetRequiredKeyedService<AdminIdentityTypeSettings<TestAppUser>>("partner").Key);
    }

    private static IdentityHost Ef(Action<AdminKitBuilder> users, bool tokenProviders = true) =>
        IdentityHost.Create<TestAppUser, IdentityRole, AppDbContext>(Cs, users, tokenProviders);

    private static IdentityHost Memory<TStore>(Action<AdminKitBuilder> users)
        where TStore : class, IUserStore<TestAppUser> =>
        IdentityHost.Create(Cs, s => s.AddSingleton<MemoryUsers>().AddIdentityCore<TestAppUser>().AddUserStore<TStore>(), users);

    private static InvalidOperationException Fails(Action<AdminIdentityUserOptions<TestAppUser>> configure, Expression<Func<TestAppUser, bool>>? filter = null) =>
        Assert.Throws<InvalidOperationException>(() => Ef(b => b.AddIdentityUsers("customer", filter ?? IsCustomer, o =>
        {
            o.Type.DisplayName = "Customers";
            configure(o);
        })));

    private static void Blockless(AdminIdentityUserOptions<TestAppUser> o)
    {
        o.Type.DisplayName = "Customers";
        o.Type.Capabilities = AdminUserCapabilities.EditProfile;
    }

    private static AdminUserField Text(string key, bool editable = false) =>
        new() { Key = key, Label = key, Kind = AdminUserFieldKind.Text, Editable = editable };

    private static AdminIdentityTypeSettings<TestAppUser> Settings(IdentityHost host, string key = "customer") =>
        host.Services.GetRequiredKeyedService<AdminIdentityTypeSettings<TestAppUser>>(key);
}
