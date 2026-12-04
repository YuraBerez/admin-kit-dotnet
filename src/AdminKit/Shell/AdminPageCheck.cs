namespace AdminKit.Shell;

/// <summary>
/// Asks the route view of the circuit to check the current page again, from the database. The
/// layout's error boundary asks after a denied action (<see cref="AdminForbiddenException"/>), so a
/// page that the admin may no longer open goes to the access-denied content (plan R8).
/// </summary>
internal sealed class AdminPageCheck
{
    public event EventHandler? Requested;

    public void Request() => Requested?.Invoke(this, EventArgs.Empty);
}
