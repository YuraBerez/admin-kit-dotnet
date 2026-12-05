using Microsoft.AspNetCore.Authorization;

namespace AdminKit.Authorization;

/// <summary>
/// The page serves every entity from one route with the parameter <c>{entity}</c>, and needs the
/// permission <c>entities.&lt;entity&gt;.&lt;verb&gt;</c> of the entity in the route. Internal: only
/// AdminKit pages can use it. The endpoint needs a signed-in admin; the route view checks the
/// entity permission before the page renders, and without route values the check denies
/// (<see cref="AdminPageAccess.Entity"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
internal sealed class AdminEntityPermissionAttribute : AuthorizeAttribute
{
    public AdminEntityPermissionAttribute(string verb)
        : base(AdminKitSchemeName.Value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        Verb = verb;
        AuthenticationSchemes = AdminKitSchemeName.Value;
    }

    /// <summary>The last segment of the permission, for example <c>read</c>.</summary>
    public string Verb { get; }
}
