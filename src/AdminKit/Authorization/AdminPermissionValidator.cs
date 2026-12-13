using AdminKit.Entities;
using AdminKit.Modules;
using AdminKit.Users;
using Microsoft.Extensions.Options;

namespace AdminKit.Authorization;

/// <summary>
/// Adds the errors of the module catalog, the permission registry, the page scan and the code roles to the options
/// validation on start, with the errors of the user types and of the entities (also the EF model checks).
/// </summary>
internal sealed class AdminPermissionValidator(AdminModuleCatalog catalog, AdminPermissionRegistry registry, AdminUserTypeCatalog userTypes, AdminEntityCatalog entities, IServiceProvider services) : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<string> errors = [.. catalog.Errors, .. userTypes.Errors, .. entities.Errors, .. entities.CheckModel(services), .. registry.Errors, .. AdminCodeRoleRules.Validate(options.CodeRoles, registry), .. AdminDashboardLayout.Validate(options.Dashboard, catalog)];
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
