namespace AdminKit.Components;

/// <summary>
/// Collects the actors that the <c>AdminActorName</c> components of a page show and resolves them with
/// one call. A table flushes after it renders a page; an <c>AdminActorName</c> outside a table flushes
/// itself. A new page of a table starts a new round, so a renamed actor shows its new name.
/// </summary>
internal sealed class AdminActorDirectory(Actors.AdminActorLookup lookup)
{
    private readonly object _gate = new();
    private readonly Dictionary<AdminActorRef, string> _names = [];
    private readonly HashSet<AdminActorRef> _asked = [];
    private readonly List<AdminActorName> _members = [];
    private int _busy;

    /// <summary>True while a table loads a page or has not flushed its names yet: the table does the flush then. At other times a component flushes itself.</summary>
    public bool TableBusy => Volatile.Read(ref _busy) > 0;

    public void TableBusyBegin() => Interlocked.Increment(ref _busy);

    public void TableBusyEnd() => Interlocked.Decrement(ref _busy);

    public void Register(AdminActorName member)
    {
        lock (_gate)
        {
            _members.Add(member);
        }
    }

    public void Unregister(AdminActorName member)
    {
        lock (_gate)
        {
            _members.Remove(member);
        }
    }

    public string? NameOf(AdminActorRef actor)
    {
        lock (_gate)
        {
            return _names.GetValueOrDefault(actor);
        }
    }

    /// <summary>Forgets the asked IDs: the next flush resolves again and replaces the names. A name stays until then, so another table keeps its names.</summary>
    public void NewRound()
    {
        lock (_gate)
        {
            _asked.Clear();
        }
    }

    /// <summary>Resolves the actors that no call asked for yet, in one call, and refreshes their components.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        AdminActorRef[] pending;
        lock (_gate)
        {
            pending = [.. _members.Where(m => m.NeedsName).Select(m => m.Actor).Where(a => !_asked.Contains(a)).Distinct().Take(Actors.AdminActorResolver.MaxActors)];
            _asked.UnionWith(pending);
        }

        if (pending.Length == 0)
        {
            return;
        }

        IReadOnlyDictionary<AdminActorRef, string> names;
        try
        {
            names = await lookup.ResolveAsync(pending, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A name is a nicety: the short ID stays.
            return;
        }

        AdminActorName[] refresh;
        lock (_gate)
        {
            foreach (var (actor, name) in names)
            {
                _names[actor] = name;
            }

            refresh = [.. _members.Where(m => names.ContainsKey(m.Actor))];
        }

        foreach (var member in refresh)
        {
            await member.RefreshAsync().ConfigureAwait(false);
        }
    }
}
