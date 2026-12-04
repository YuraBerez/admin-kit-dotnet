namespace AdminKit.Data;

/// <summary>
/// The grant role is the migration role itself or owns schema <c>admin</c>. A grant to it is not
/// needed, and the revoke on the history table would lock the owner out of it.
/// </summary>
internal sealed class GrantRoleRejectedException : Exception
{
    public GrantRoleRejectedException()
    {
    }

    public GrantRoleRejectedException(string message)
        : base(message)
    {
    }

    public GrantRoleRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
