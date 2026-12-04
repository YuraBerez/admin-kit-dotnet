using Microsoft.Extensions.Options;

namespace AdminKit.Authorization;

/// <summary>Adds the errors of the permission registry and the page scan to the options validation on start.</summary>
internal sealed class AdminPermissionValidator(AdminPermissionRegistry registry) : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options) =>
        registry.Errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(registry.Errors);
}
