using System.Collections.Concurrent;
using System.Net;

namespace AdminKit.TestModule;

/// <summary>A user of the fake stores.</summary>
/// <param name="Type">The user type key that owns the user.</param>
public sealed record FakeUser(string Type, string Id, string DisplayName, string? Email = null, bool IsBlocked = false, DateTimeOffset? CreatedAt = null)
{
    /// <summary>The field values.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; init; } = new Dictionary<string, object?>();

    /// <summary>The new email of a change that waits for confirmation.</summary>
    public string? PendingEmail { get; init; }

    /// <summary>The last sign-in.</summary>
    public DateTimeOffset? LastSignInAt { get; init; }

    /// <summary>The concurrency token.</summary>
    public string? Version { get; init; }
}

/// <summary>What a store saw in its <see cref="IAdminContext"/> during a call.</summary>
public sealed record FakeStoreCall(string Type, string Operation, string ActorId, IPAddress? RemoteIp, string CorrelationId, int StoreInstance);

/// <summary>
/// The in-memory users of every fake store and the switches of a test: throw, a gate that holds
/// a call (honoring the cancellation token or not), no total count, extra or bad items. Counts
/// the calls, the store instances and their disposals.
/// </summary>
public sealed class FakeUserData
{
    private int _created;
    private int _disposed;

    /// <summary>The users of all types; each store sees only those of its key.</summary>
    public ConcurrentBag<FakeUser> Users { get; } = [];

    /// <summary>Every store call, in order.</summary>
    public ConcurrentQueue<FakeStoreCall> Calls { get; } = new();

    /// <summary>The last query of a search.</summary>
    public AdminUserQuery? LastQuery { get; set; }

    /// <summary>Thrown by the next calls when set.</summary>
    public Exception? Throw { get; set; }

    /// <summary>Holds every call until it completes.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>False: a held call ignores the cancellation token.</summary>
    public bool HonorCancellation { get; set; } = true;

    /// <summary>When set, a store that honors the token stops only after this gate opens.</summary>
    public TaskCompletionSource? StopGate { get; set; }

    /// <summary>True: a search returns no total count (paging by HasMore).</summary>
    public bool NoTotal { get; set; }

    /// <summary>Items that a search adds to its page (for bad-data tests).</summary>
    public IReadOnlyList<AdminUserSummary> ExtraItems { get; set; } = [];

    /// <summary>The stats parts that <see cref="FakeUserStore"/> supports.</summary>
    public AdminUserStatsParts StatsParts { get; set; } = AdminUserStatsParts.Created | AdminUserStatsParts.LastSignIn | AdminUserStatsParts.Blocked | AdminUserStatsParts.EmailConfirmation;

    /// <summary>The count of write calls.</summary>
    public int Writes { get; set; }

    /// <summary>The requests of the write calls that reached the store write (after its find), in order.</summary>
    public ConcurrentQueue<object> Requests { get; } = new();

    /// <summary>When set, a write of a known user returns this result instead of a success.</summary>
    public AdminUserResult? WriteResult { get; set; }

    /// <summary>The result of a write of a known user by user ID; before <see cref="WriteResult"/>.</summary>
    public ConcurrentDictionary<string, AdminUserResult> ResultFor { get; } = new(StringComparer.Ordinal);

    /// <summary>The count of store instances.</summary>
    public int Created => Volatile.Read(ref _created);

    /// <summary>The count of disposed store instances.</summary>
    public int Disposed => Volatile.Read(ref _disposed);

    /// <summary>Two customers, one blocked, and two partners; IDs with characters that need encoding.</summary>
    public static FakeUserData Seeded()
    {
        var data = new FakeUserData();
        var created = new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero);
        data.Users.Add(new FakeUser("customer", "c-1", "Ada Customer", "ada@example.com", CreatedAt: created)
        {
            Values = new Dictionary<string, object?> { ["plan"] = "pro", ["verified"] = true, ["website"] = "https://example.com/ada", ["score"] = 7L },
            PendingEmail = "ada.new@example.com",
            LastSignInAt = created.AddDays(3),
            Version = "v1",
        });
        data.Users.Add(new FakeUser("customer", "c/2+x", "Bob Customer", "bob@example.com", IsBlocked: true, CreatedAt: created.AddDays(1)) { Values = new Dictionary<string, object?> { ["plan"] = "free", ["verified"] = false, ["website"] = "javascript:alert(1)" } });
        data.Users.Add(new FakeUser("partner", "p-1", "Pat Partner", "pat@example.com", CreatedAt: created));
        data.Users.Add(new FakeUser("partner", "p|2", "Quinn Partner", "quinn@example.com", CreatedAt: created));
        return data;
    }

    internal int OnCreated() => Interlocked.Increment(ref _created);

    internal void OnDisposed() => Interlocked.Increment(ref _disposed);

    internal async Task BeforeCallAsync(string type, string operation, IAdminContext context, int instance, CancellationToken cancellationToken)
    {
        Calls.Enqueue(new FakeStoreCall(type, operation, context.Actor.Id, context.RemoteIp, context.CorrelationId, instance));
        if (Gate is { } gate)
        {
            if (HonorCancellation)
            {
                try
                {
                    await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (StopGate is { } stop)
                {
                    // A real store needs a round trip to stop after the cancel.
                    await stop.Task.ConfigureAwait(false);
                    throw;
                }
            }
            else
            {
                await gate.Task.ConfigureAwait(false);
            }
        }

        if (Throw is { } exception)
        {
            throw exception;
        }
    }
}
