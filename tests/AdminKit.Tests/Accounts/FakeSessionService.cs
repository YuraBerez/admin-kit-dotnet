using AdminKit.Accounts;

namespace AdminKit.Tests.Accounts;

/// <summary>An in-memory sessions service for the page tests.</summary>
internal sealed class FakeSessionService : IAdminSessionService
{
    public List<AdminSessionSummary> Sessions { get; } = [];

    public List<string> Calls { get; } = [];

    public Exception? NextError { get; set; }

    public Task<IReadOnlyList<AdminSessionSummary>> ListAsync(Guid? adminId = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"list {adminId}");
        return Task.FromResult<IReadOnlyList<AdminSessionSummary>>([.. Sessions]);
    }

    public Task RevokeAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        Calls.Add($"revoke {sessionId}");
        return Fail();
    }

    public async Task<int> RevokeAllAsync(Guid? adminId = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"revoke-all {adminId}");
        await Fail();
        return Sessions.Count(s => !s.IsCurrent);
    }

    private Task Fail()
    {
        if (NextError is { } error)
        {
            NextError = null;
            throw error;
        }

        return Task.CompletedTask;
    }
}
