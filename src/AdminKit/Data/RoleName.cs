namespace AdminKit.Data;

/// <summary>Rules for the role name of a runtime grant (<c>--grant-to</c>, <c>MigrationsGrantTo</c>).</summary>
internal static class RoleName
{
    /// <summary>Returns an error message, or null when the name is allowed.</summary>
    public static string? Validate(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return "the role name is empty.";
        }

        if (string.Equals(role, "public", StringComparison.OrdinalIgnoreCase))
        {
            return "'public' is not allowed: a grant to PUBLIC gives the rights to every role.";
        }

        if (role.StartsWith("pg_", StringComparison.OrdinalIgnoreCase))
        {
            return "role names that start with 'pg_' are reserved for PostgreSQL system roles.";
        }

        return null;
    }
}
