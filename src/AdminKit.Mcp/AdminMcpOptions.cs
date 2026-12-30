namespace AdminKit.Mcp;

/// <summary>
/// The settings of the MCP server of AdminKit (<c>AddMcp</c>). Every entity that the admin registers is
/// readable over MCP by default; writes, actions and the reveal of sensitive values are opt-ins for
/// each entity. The start fails with a clear message for an opt-in that the entity does not support.
/// </summary>
public sealed class AdminMcpOptions
{
    /// <summary>The longest <see cref="MaxTokenLifetime"/>: 30 days.</summary>
    internal static readonly TimeSpan TokenLifetimeCeiling = TimeSpan.FromDays(30);

    /// <summary>The longest <see cref="TokenIdleTimeout"/>: 7 days.</summary>
    internal static readonly TimeSpan IdleTimeoutCeiling = TimeSpan.FromDays(7);

    /// <summary>The smallest <see cref="RowBudgetPerHour"/>.</summary>
    internal const int MinRowBudget = 50;

    /// <summary>The largest <see cref="RowBudgetPerHour"/>.</summary>
    internal const int MaxRowBudget = 10_000;

    private readonly Dictionary<string, AdminMcpEntityOptions> _entities = new(StringComparer.Ordinal);
    private readonly HashSet<string> _excluded = new(StringComparer.Ordinal);

    /// <summary>The opt-ins of a registered entity. A second call for the same key changes the same opt-ins.</summary>
    /// <param name="key">The key of an entity that the host registered with <c>AddEntity</c>.</param>
    /// <param name="configure">Sets the opt-ins, for example <c>e =&gt; e.AllowUpdate()</c>.</param>
    /// <returns>These options.</returns>
    public AdminMcpOptions Entity(string key, Action<AdminMcpEntityOptions> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(configure);
        if (!_entities.TryGetValue(key, out var entity))
        {
            entity = new AdminMcpEntityOptions();
            _entities.Add(key, entity);
        }

        configure(entity);
        return this;
    }

    /// <summary>Removes a registered entity from MCP: no tool reads or changes it.</summary>
    /// <param name="key">The key of an entity that the host registered with <c>AddEntity</c>.</param>
    /// <returns>These options.</returns>
    public AdminMcpOptions ExcludeEntity(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _excluded.Add(key);
        return this;
    }

    /// <summary>The opt-ins of the feature flags tools. They need the feature flags module.</summary>
    public AdminMcpFeatureFlagsOptions FeatureFlags { get; } = new();

    /// <summary>
    /// The longest lifetime that an admin can give a token at issue: 1 to 30 days. The default is 30 days.
    /// </summary>
    public TimeSpan MaxTokenLifetime { get; set; } = TokenLifetimeCeiling;

    /// <summary>
    /// A token that is not used for this time stops working: 1 to 7 days. The default is 7 days.
    /// </summary>
    public TimeSpan TokenIdleTimeout { get; set; } = IdleTimeoutCeiling;

    /// <summary>
    /// The number of rows that one token can read in one hour: 50 to 10,000. The default is 1,000.
    /// </summary>
    public int RowBudgetPerHour { get; set; } = 1_000;

    /// <summary>The rate limits of the endpoint, for each instance of the host.</summary>
    public AdminMcpRateLimitOptions RateLimits { get; } = new();

    /// <summary>The opt-ins for each entity key, in the order of the first call.</summary>
    internal IReadOnlyDictionary<string, AdminMcpEntityOptions> Entities => _entities;

    /// <summary>The keys of the excluded entities.</summary>
    internal IReadOnlySet<string> Excluded => _excluded;

    /// <summary>The checks that need no entity and no module: the bounds of the numbers. It throws on the first error.</summary>
    internal void Validate()
    {
        if (MaxTokenLifetime < TimeSpan.FromDays(1) || MaxTokenLifetime > TokenLifetimeCeiling)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTokenLifetime), MaxTokenLifetime, "AdminMcpOptions.MaxTokenLifetime must be 1 to 30 days.");
        }

        if (TokenIdleTimeout < TimeSpan.FromDays(1) || TokenIdleTimeout > IdleTimeoutCeiling)
        {
            throw new ArgumentOutOfRangeException(nameof(TokenIdleTimeout), TokenIdleTimeout, "AdminMcpOptions.TokenIdleTimeout must be 1 to 7 days.");
        }

        if (RowBudgetPerHour is < MinRowBudget or > MaxRowBudget)
        {
            throw new ArgumentOutOfRangeException(nameof(RowBudgetPerHour), RowBudgetPerHour, $"AdminMcpOptions.RowBudgetPerHour must be {MinRowBudget} to {MaxRowBudget}.");
        }

        RateLimits.Validate();
    }
}

/// <summary>The MCP opt-ins of one entity. Reads need no opt-in.</summary>
public sealed class AdminMcpEntityOptions
{
    private readonly HashSet<string> _actions = new(StringComparer.Ordinal);

    internal AdminMcpEntityOptions()
    {
    }

    /// <summary>The create tool can add rows. The entity must enable <c>AdminEntityOperations.Create</c>.</summary>
    /// <returns>These options.</returns>
    public AdminMcpEntityOptions AllowCreate()
    {
        CanCreate = true;
        return this;
    }

    /// <summary>
    /// The update tool can change rows. The entity must enable <c>AdminEntityOperations.Update</c> and have an
    /// EF concurrency token of type <see cref="uint"/>, <see cref="byte"/>[], <see cref="int"/>, <see cref="long"/>,
    /// <see cref="Guid"/>, <see cref="DateTime"/> or <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <returns>These options.</returns>
    public AdminMcpEntityOptions AllowUpdate()
    {
        CanUpdate = true;
        return this;
    }

    /// <summary>
    /// The row action tool can run these actions: actions of the entity (<c>e.AddAction</c>), and
    /// <c>entities.&lt;key&gt;.delete</c> and <c>entities.&lt;key&gt;.restore</c> when the entity has them. The delete
    /// fails at start for a hard delete with a dependent that cascades (or is set to null), and for an entity whose title
    /// crosses into another entity; the restore fails at start for such a title too.
    /// </summary>
    /// <param name="ids">The action IDs.</param>
    /// <returns>These options.</returns>
    public AdminMcpEntityOptions AllowActions(params string[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        foreach (var id in ids)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(ids));
            _actions.Add(id);
        }

        return this;
    }

    /// <summary>
    /// A token with the update permission of the entity can read its sensitive values. It needs
    /// <see cref="AllowUpdate"/>. Without it, every sensitive value is masked over MCP.
    /// </summary>
    /// <returns>These options.</returns>
    public AdminMcpEntityOptions RevealSensitive()
    {
        CanReveal = true;
        return this;
    }

    /// <summary>
    /// The host accepts that the write handler of the entity (<c>UseHandler</c>) owns what the MCP start checks cannot
    /// see in host code: the delete cascade, and a query filter or base scope that the check cannot read. Without it, a
    /// write opt-in (<see cref="AllowCreate"/>, <see cref="AllowUpdate"/>, or the delete action in
    /// <see cref="AllowActions"/>) on an entity with a handler fails at start. The other MCP field rules (no host
    /// setter, a mapped scalar path, no sensitive field, not the soft-delete member, the foreign key and scope checks)
    /// still apply. It needs an entity with a handler.
    /// </summary>
    /// <returns>These options.</returns>
    public AdminMcpEntityOptions TrustHandler()
    {
        TrustsHandler = true;
        return this;
    }

    internal bool TrustsHandler { get; private set; }

    internal bool CanCreate { get; private set; }

    internal bool CanUpdate { get; private set; }

    internal bool CanReveal { get; private set; }

    internal IReadOnlySet<string> Actions => _actions;
}

/// <summary>The MCP opt-ins of the feature flags tools.</summary>
public sealed class AdminMcpFeatureFlagsOptions
{
    internal AdminMcpFeatureFlagsOptions()
    {
    }

    /// <summary>
    /// The flag tools can set and reset values. The default is false (read only). It needs the feature
    /// flags module (<c>AddFeatureFlags</c>).
    /// </summary>
    public bool AllowWrites { get; set; }
}

/// <summary>The rate limits of the MCP endpoint, for each instance of the host. Each value is above 0.</summary>
public sealed class AdminMcpRateLimitOptions
{
    internal AdminMcpRateLimitOptions()
    {
    }

    /// <summary>The calls of one token in one minute. The default is 120.</summary>
    public int CallsPerMinute { get; set; } = 120;

    /// <summary>The write calls of one token in one minute, at most <see cref="CallsPerMinute"/>. The default is 20.</summary>
    public int WriteCallsPerMinute { get; set; } = 20;

    /// <summary>The failed authentications of one IP address in one minute. The default is 10.</summary>
    public int FailedAuthenticationsPerMinute { get; set; } = 10;

    internal void Validate()
    {
        if (CallsPerMinute <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CallsPerMinute), CallsPerMinute, "AdminMcpOptions.RateLimits.CallsPerMinute must be above 0.");
        }

        if (WriteCallsPerMinute <= 0 || WriteCallsPerMinute > CallsPerMinute)
        {
            throw new ArgumentOutOfRangeException(nameof(WriteCallsPerMinute), WriteCallsPerMinute, "AdminMcpOptions.RateLimits.WriteCallsPerMinute must be above 0 and at most CallsPerMinute.");
        }

        if (FailedAuthenticationsPerMinute <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(FailedAuthenticationsPerMinute), FailedAuthenticationsPerMinute, "AdminMcpOptions.RateLimits.FailedAuthenticationsPerMinute must be above 0.");
        }
    }
}
