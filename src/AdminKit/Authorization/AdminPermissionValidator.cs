using AdminKit.Modules;
using Microsoft.Extensions.Options;

namespace AdminKit.Authorization;

/// <summary>
/// Adds the errors of the module catalog, the permission registry, the page scan and the code roles to the options
/// validation on start.
/// </summary>
internal sealed class AdminPermissionValidator(AdminModuleCatalog catalog, AdminPermissionRegistry registry) : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> errors = [.. catalog.Errors, .. registry.Errors, .. AdminCodeRoleRules.Validate(options.CodeRoles, registry)];
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
