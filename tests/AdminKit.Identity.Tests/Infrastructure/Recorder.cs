using System.Collections.Concurrent;

namespace AdminKit.Identity.Tests.Infrastructure;

/// <summary>Records the calls of the host callbacks of a test; a test can make a callback throw.</summary>
public sealed class Recorder
{
    public ConcurrentQueue<AdminIdentityEmailChangeContext<TestAppUser>> Confirmations { get; } = new();

    public ConcurrentQueue<AdminIdentityEmailChangeNoticeContext<TestAppUser>> Notices { get; } = new();

    public ConcurrentQueue<AdminIdentityPasswordResetContext<TestAppUser>> Resets { get; } = new();

    public ConcurrentQueue<AdminIdentityBlockContext<TestAppUser>> Blocks { get; } = new();

    /// <summary>Runs in a callback after the record, for example to throw.</summary>
    public Action<string, CancellationToken>? OnCall { get; set; }

    public int Calls => Confirmations.Count + Notices.Count + Resets.Count + Blocks.Count;

    /// <summary>Sets the four callbacks on the options.</summary>
    public void Attach(AdminIdentityUserOptions<TestAppUser> o)
    {
        o.SendEmailChangeConfirmation = (c, ct) => Record(Confirmations, c, nameof(o.SendEmailChangeConfirmation), ct);
        o.NotifyOldEmail = (c, ct) => Record(Notices, c, nameof(o.NotifyOldEmail), ct);
        o.SendPasswordReset = (c, ct) => Record(Resets, c, nameof(o.SendPasswordReset), ct);
        o.OnBlockChanged = (c, ct) => Record(Blocks, c, nameof(o.OnBlockChanged), ct);
    }

    private Task Record<T>(ConcurrentQueue<T> queue, T context, string name, CancellationToken cancellationToken)
    {
        queue.Enqueue(context);
        OnCall?.Invoke(name, cancellationToken);
        return Task.CompletedTask;
    }
}
