using System.Security.Claims;
using AdminKit.Entities;
using AdminKit.Mcp.Tokens;
using AdminKit.Security;

namespace AdminKit.Mcp.Pipeline;

/// <summary>What a tool does, for the pipeline rules (ADR-0024, "Audit", "Rate limits").</summary>
internal enum AdminMcpToolKind
{
    /// <summary>A read: aggregated audit, read gate, row budget.</summary>
    Read = 1,

    /// <summary>An audit-log read: one entry at once with the returned entry IDs (fail closed).</summary>
    AuditRead = 2,

    /// <summary>A write: read-only refusal, write limit, database re-check, one entry at once.</summary>
    Write = 3,
}

/// <summary>
/// The call of a tool, for the tool code (scoped; the call filter starts it). A tool reads rows only through
/// <see cref="Rows"/> and audit entries only through <see cref="AuditLog"/>.
/// </summary>
internal interface IAdminMcpCall
{
    Guid TokenId { get; }

    string Tool { get; }

    AdminMcpRows Rows { get; }

    AdminMcpAuditReads AuditLog { get; }

    /// <summary>The entity writes; only a <see cref="AdminMcpToolKind.Write"/> tool with a token that can write.</summary>
    AdminMcpWrites Writes { get; }

    /// <summary>The admin of the token.</summary>
    Guid AdminId { get; }

    /// <summary>The display name of the admin of the token.</summary>
    string AdminName { get; }

    /// <summary>True when the token is read only.</summary>
    bool ReadOnly { get; }

    /// <summary>True when the principal is MFA-grade now (inside the MFA window of the token).</summary>
    bool MfaGrade { get; }

    /// <summary>
    /// The token as the authenticator read it for this request (up to the age of the token cache, 10 s), or null when
    /// another authenticator signed the request in.
    /// </summary>
    McpTokenSnapshot? Token { get; }

    /// <summary>Adds the entity to the read aggregate with no row (a tool that reads no row of it, such as describe_entity).</summary>
    void NoteEntity(AdminEntity entity);
}

/// <summary>The token of a call, for <c>whoami</c>. It never has the token text or its hash.</summary>
internal sealed record McpTokenSnapshot(Guid Id, string Name, string Prefix, bool ReadOnly, DateTimeOffset ExpiresAt, DateTimeOffset? MfaUntil);

/// <summary>The <see cref="IAdminMcpCall"/> of the request scope.</summary>
internal sealed class AdminMcpCall(AdminMcpCallState state, AdminMcpRows rows, AdminMcpAuditReads auditLog, AdminMcpWrites writes, McpTokenRequestState token) : IAdminMcpCall
{
    public Guid AdminId => state.Require().AdminId;

    public string AdminName => state.Require().User.FindFirst(ClaimTypes.Name)?.Value ?? string.Empty;

    public bool ReadOnly => state.Require().ReadOnly;

    public bool MfaGrade => state.Require().User.HasClaim(c => c.Type == AdminClaims.Amr && c.Value == AdminClaims.Mfa);

    public McpTokenSnapshot? Token =>
        token.State is { } s && s.Id == state.Require().TokenId
            ? new McpTokenSnapshot(s.Id, s.Name, s.Prefix, s.ReadOnly, s.ExpiresAt, s.MfaUntil)
            : null;

    public void NoteEntity(AdminEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.Require().Read(entity.Key, []);
    }

    public Guid TokenId => state.Require().TokenId;

    public string Tool => state.Require().Tool;

    public AdminMcpRows Rows { get; } = rows;

    public AdminMcpAuditReads AuditLog { get; } = auditLog;

    public AdminMcpWrites Writes { get; } = writes;
}

/// <summary>
/// The state of the one tool call of a request scope (stateless: one <c>tools/call</c> for each POST): the
/// token, the tool and its kind, the open row leases, the row IDs for the aggregate, the entry IDs of an audit
/// read and the reveal entries.
/// </summary>
internal sealed class AdminMcpCallState
{
    private readonly Lock _lock = new();
    private readonly List<McpRowLease> _leases = [];
    private readonly Dictionary<string, (List<string> Ids, int Extra)> _reads = new(StringComparer.Ordinal);
    private readonly List<long> _entryIds = [];
    private readonly List<AdminAuditEntry> _reveals = [];
    private bool _started;
    private McpWriteNote? _write;

    public Guid TokenId { get; private set; }

    public Guid AdminId { get; private set; }

    public ClaimsPrincipal User { get; private set; } = new();

    public string Tool { get; private set; } = string.Empty;

    public AdminMcpToolKind Kind { get; private set; }

    /// <summary>True when the token principal has <c>adminkit:ro</c>.</summary>
    public bool ReadOnly { get; private set; }

    /// <summary>Starts the call. A second start in the scope throws (fail closed).</summary>
    public void Start(Guid tokenId, Guid adminId, ClaimsPrincipal user, string tool, AdminMcpToolKind kind)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_lock)
        {
            if (_started)
            {
                throw new InvalidOperationException("AdminKit MCP: a second tool call in one request scope.");
            }

            if (!Enum.IsDefined(kind))
            {
                throw new InvalidOperationException($"AdminKit MCP: the tool '{tool}' has no kind.");
            }

            _started = true;
            TokenId = tokenId;
            AdminId = adminId;
            User = user;
            Tool = tool;
            Kind = kind;
            ReadOnly = user.HasClaim(c => c.Type == AdminMcpClaims.ReadOnly);
        }
    }

    /// <summary>This state; throws when the call did not start (a helper outside a tool call).</summary>
    public AdminMcpCallState Require()
    {
        lock (_lock)
        {
            return _started ? this : throw new InvalidOperationException("AdminKit MCP: no tool call is running in this scope.");
        }
    }

    /// <summary>
    /// Requires a write: a <see cref="AdminMcpToolKind.Write"/> tool (so the filter ran the write limit, the
    /// database re-check and the call entry) and a token without <c>adminkit:ro</c>. A write tool that is registered
    /// with another kind by mistake fails here, closed.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public void RequireWrite()
    {
        if (Require().ReadOnly)
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.ReadOnlyToken);
        }

        RequireKind(AdminMcpToolKind.Write);
    }

    /// <summary>Requires the kind of the running call.</summary>
    public void RequireKind(AdminMcpToolKind kind)
    {
        if (Require().Kind != kind)
        {
            throw new InvalidOperationException($"AdminKit MCP: the tool '{Tool}' is a {Kind} tool; this helper is for {kind} tools.");
        }
    }

    public void Track(McpRowLease lease)
    {
        lock (_lock)
        {
            _leases.Add(lease);
        }
    }

    /// <summary>Adds rows to the aggregate of the entity: the row IDs and <paramref name="extraRows"/> rows with no ID (child rows).</summary>
    public void Read(string entity, IEnumerable<string> ids, int extraRows = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(extraRows);
        lock (_lock)
        {
            if (!_reads.TryGetValue(entity, out var read))
            {
                read = ([], 0);
            }

            read.Ids.AddRange(ids);
            _reads[entity] = (read.Ids, read.Extra + extraRows);
        }
    }

    /// <summary>The write of a write tool, for its call entry: the entity, the row IDs, the status and the preview flag.</summary>
    public void Wrote(string entity, IReadOnlyList<string> ids, string status, bool preview)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(status);
        lock (_lock)
        {
            _write = new McpWriteNote(entity, [.. ids], status, preview);
        }
    }

    /// <summary>The write of the call, or null.</summary>
    public McpWriteNote? Write
    {
        get
        {
            lock (_lock)
            {
                return _write;
            }
        }
    }

    public void Reveal(AdminAuditEntry entry)
    {
        lock (_lock)
        {
            _reveals.Add(entry);
        }
    }

    public void EntryIds(IEnumerable<long> ids)
    {
        lock (_lock)
        {
            _entryIds.AddRange(ids);
        }
    }

    /// <summary>The row IDs by entity key.</summary>
    public IReadOnlyDictionary<string, List<string>> Reads
    {
        get
        {
            lock (_lock)
            {
                return _reads.ToDictionary(p => p.Key, p => p.Value.Ids.ToList(), StringComparer.Ordinal);
            }
        }
    }

    /// <summary>The rows with no ID (child rows) by entity key.</summary>
    public int ExtraRows(string entity)
    {
        lock (_lock)
        {
            return _reads.TryGetValue(entity, out var read) ? read.Extra : 0;
        }
    }

    public IReadOnlyList<long> AuditEntryIds
    {
        get
        {
            lock (_lock)
            {
                return [.. _entryIds];
            }
        }
    }

    public IReadOnlyList<AdminAuditEntry> Reveals
    {
        get
        {
            lock (_lock)
            {
                return [.. _reveals];
            }
        }
    }

    /// <summary>
    /// Settles every open lease: <c>maxRows</c> after a successful call (a helper bug), 0 after a failed or
    /// canceled call (the helper settles at once after the service returns, so an open lease read no row).
    /// </summary>
    /// <returns>The number of leases that were still open.</returns>
    public int SettleOpen(bool succeeded)
    {
        List<McpRowLease> open;
        lock (_lock)
        {
            open = [.. _leases.Where(l => !l.IsSettled)];
        }

        var count = 0;
        foreach (var lease in open)
        {
            if (lease.Settle(succeeded ? lease.MaxRows : 0))
            {
                count++;
            }
        }

        return count;
    }
}

/// <summary>The write of one write tool call, for its <c>adminkit_mcp.tool.call</c> entry. It holds no value.</summary>
internal sealed record McpWriteNote(string Entity, IReadOnlyList<string> Ids, string Status, bool Preview);

/// <summary>
/// The database re-check of a write or a reveal: <c>read_only_token</c> for a read-only token,
/// <c>token_not_valid</c> for every other refusal, and an <c>adminkit_mcp.token.rejected</c> entry with the
/// admin as the target for a refusal of a found token.
/// </summary>
internal sealed class AdminMcpTokenRecheck(IMcpTokenCheck check, McpRejectedAudit rejected, IAdminContext context)
{
    /// <exception cref="AdminMcpRefusal">The token may not do <paramref name="use"/>.</exception>
    public async Task EnsureAsync(AdminMcpCallState state, McpTokenUse use, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.ReadOnly)
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.ReadOnlyToken);
        }

        var refusal = await check.CheckAsync(state.User, use, cancellationToken).ConfigureAwait(false);
        switch (refusal)
        {
            case null:
                return;
            case McpTokenRefusal.ReadOnly:
                throw new AdminMcpRefusal(AdminMcpErrorCodes.ReadOnlyToken);
            case McpTokenRefusal.NotToken:
                throw new AdminMcpRefusal(AdminMcpErrorCodes.TokenNotValid);
            default:
                await rejected.WriteAsync(context.RemoteIp, context.CorrelationId, state.TokenId, state.AdminId, refusal.Value, cancellationToken).ConfigureAwait(false);
                throw new AdminMcpRefusal(AdminMcpErrorCodes.TokenNotValid);
        }
    }
}
