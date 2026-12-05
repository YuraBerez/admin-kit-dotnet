using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit;

/// <summary>
/// The start checks of one Identity user type that need the built container (I8, I9, I11;
/// docs/plans/identity.md, section 10). They run with the AdminKit start checks, so every error
/// goes into one <see cref="OptionsValidationException"/>.
/// </summary>
internal sealed class AdminIdentityStartCheck<TUser>(AdminIdentityTypeSettings<TUser> settings, IServiceScopeFactory scopes) : IValidateOptions<AdminKitOptions>
    where TUser : class
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        var prefix = $"AddIdentityUsers<{typeof(TUser).Name}>(\"{settings.Key}\")";
        var errors = new List<string>();
        using (var scope = scopes.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetService<UserManager<TUser>>();
            if (userManager is null)
            {
                // I8.
                errors.Add($"{prefix}: UserManager<{typeof(TUser).Name}> is not registered. Call services.AddIdentity or services.AddIdentityCore<{typeof(TUser).Name}>().");
                return ValidateOptionsResult.Fail(errors);
            }

            if (!userManager.SupportsQueryableUsers)
            {
                // I8.
                errors.Add($"{prefix}: the Identity user store does not implement IQueryableUserStore. AdminKit.Identity needs a queryable store (for example AddEntityFrameworkStores).");
            }

            // I9.
            var tokens = scope.ServiceProvider.GetRequiredService<IOptions<IdentityOptions>>().Value.Tokens;
            if (Has(AdminUserCapabilities.ChangeEmail) && !tokens.ProviderMap.ContainsKey(tokens.ChangeEmailTokenProvider))
            {
                errors.Add($"{prefix}: ChangeEmail needs the token provider '{tokens.ChangeEmailTokenProvider}', which is not registered. Call AddDefaultTokenProviders().");
            }

            if (Has(AdminUserCapabilities.ResetPassword) && !tokens.ProviderMap.ContainsKey(tokens.PasswordResetTokenProvider))
            {
                errors.Add($"{prefix}: ResetPassword needs the token provider '{tokens.PasswordResetTokenProvider}', which is not registered. Call AddDefaultTokenProviders().");
            }

            // I11.
            if (Has(AdminUserCapabilities.Block) && !(userManager.SupportsUserLockout && userManager.SupportsUserSecurityStamp))
            {
                errors.Add($"{prefix}: Block needs an Identity user store with lockout and security stamps (IUserLockoutStore, IUserSecurityStampStore). Use such a store, or turn Block off in o.Type.Capabilities.");
            }
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private bool Has(AdminUserCapabilities capability) => (settings.Wanted & capability) == capability;
}
