using Microsoft.AspNetCore.Authorization;

namespace AdminKit;

/// <summary>The authorization requirement of <see cref="AdminPermissionAttribute"/>. AdminKit handles it.</summary>
internal sealed class AdminPermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;

    public override string ToString() => $"AdminKit permission '{Permission}'";
}
