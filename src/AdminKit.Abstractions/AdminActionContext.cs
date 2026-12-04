namespace AdminKit;

/// <summary>What one run of an action gets for one target. Only the action runner creates it.</summary>
/// <typeparam name="TTarget">The target type.</typeparam>
public sealed class AdminActionContext<TTarget>
    where TTarget : notnull
{
    internal AdminActionContext(TTarget target, string? reason, AdminActor actor, IServiceProvider services)
    {
        Target = target;
        Reason = reason;
        Actor = actor;
        Services = services;
    }

    /// <summary>The target of this run.</summary>
    public TTarget Target { get; }

    /// <summary>The reason that the admin typed, trimmed; null when it is empty.</summary>
    public string? Reason { get; }

    /// <summary>The admin who runs the action.</summary>
    public AdminActor Actor { get; }

    /// <summary>The services of the scope of the run (the Blazor circuit or the request).</summary>
    public IServiceProvider Services { get; }
}
