using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>Registers app user types over ASP.NET Core Identity.</summary>
public static class AdminKitBuilderIdentityExtensions
{
    /// <summary>
    /// Registers an app user type over ASP.NET Core Identity (<see cref="UserManager{TUser}"/>),
    /// with a <see cref="string"/> key. The filter is required: it selects the users of this type,
    /// and the store applies it to every query and every lookup by ID. It must not read a member
    /// that the store writes. Use <c>u =&gt; true</c> only when all users of
    /// <typeparamref name="TUser"/> are of this one type; the filters of one user class must not
    /// overlap.
    /// </summary>
    /// <typeparam name="TUser">The Identity user class.</typeparam>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="key">The user type key (see <see cref="AdminKitBuilder.AddUserStore{TStore}"/>).</param>
    /// <param name="filter">The users of this type, for example <c>u =&gt; u.Kind == "customer"</c>.</param>
    /// <param name="configure">Sets the options. It runs at once.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The options break a rule (the message lists every rule), or configure threw (the inner exception).</exception>
    public static AdminKitBuilder AddIdentityUsers<TUser>(
        this AdminKitBuilder builder, string key, Expression<Func<TUser, bool>> filter, Action<AdminIdentityUserOptions<TUser>> configure)
        where TUser : IdentityUser =>
        builder.AddIdentityUsers<TUser, string>(key, filter, configure);

    /// <summary>
    /// Registers an app user type over ASP.NET Core Identity (<see cref="UserManager{TUser}"/>),
    /// with a key of type <typeparamref name="TKey"/>. See
    /// <see cref="AddIdentityUsers{TUser}(AdminKitBuilder, string, Expression{Func{TUser, bool}}, Action{AdminIdentityUserOptions{TUser}})"/>.
    /// </summary>
    /// <typeparam name="TUser">The Identity user class.</typeparam>
    /// <typeparam name="TKey">The type of the user ID.</typeparam>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="key">The user type key (see <see cref="AdminKitBuilder.AddUserStore{TStore}"/>).</param>
    /// <param name="filter">The users of this type. Required.</param>
    /// <param name="configure">Sets the options. It runs at once.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The options break a rule (the message lists every rule), or configure threw (the inner exception).</exception>
    public static AdminKitBuilder AddIdentityUsers<TUser, TKey>(
        this AdminKitBuilder builder, string key, Expression<Func<TUser, bool>> filter, Action<AdminIdentityUserOptions<TUser>> configure)
        where TUser : IdentityUser<TKey>
        where TKey : IEquatable<TKey>
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(filter); // I1.
        ArgumentNullException.ThrowIfNull(configure); // I2.

        var errors = new List<string>();
        AdminIdentityTypeSettings<TUser>? settings = null;
        builder.AddUserStore<AdminIdentityUserStore<TUser, TKey>>(key, type =>
        {
            // Before configure: a host that sets its own strings replaces these (and copies the keys).
            type.UseStrings<AdminIdentityStrings>();
            foreach (var field in AdminIdentitySetup<TUser, TKey>.BuiltInFields())
            {
                type.Fields.Add(field);
            }

            var options = new AdminIdentityUserOptions<TUser>(type);
            configure(options);
            settings = AdminIdentitySetup<TUser, TKey>.Compile(key, filter, options, errors);
            type.NotifiesOldEmail = options.NotifyOldEmail is not null;
            type.Capabilities = settings.Wanted & AdminIdentityUserStore<TUser, TKey>.Implemented;
        });

        // Thrown here, not in the callback, so that the host sees the rules and not a wrapper.
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"AddIdentityUsers<{typeof(TUser).Name}>(\"{key}\"):{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", errors)}");
        }

        var compiled = settings!;
        builder.Services.AddKeyedSingleton(key, compiled);
        builder.Services.AddSingleton<IValidateOptions<AdminKitOptions>>(sp =>
            new AdminIdentityStartCheck<TUser>(compiled, sp.GetRequiredService<IServiceScopeFactory>()));
        return builder;
    }
}
