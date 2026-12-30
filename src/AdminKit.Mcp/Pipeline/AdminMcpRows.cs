using AdminKit.Audit;
using AdminKit.Entities;
using AdminKit.Mcp.Tokens;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// The only path of a tool to entity rows (ADR-0024, D5, D8). Each helper reserves rows for the entity, calls
/// <see cref="IAdminEntityService"/> for the same entity, and settles at once with the row IDs that the
/// service returned, so the budget and the aggregate count the rows that the agent got. An architecture test
/// fails when a tool type reads rows in another way.
/// </summary>
internal sealed class AdminMcpRows(
    AdminMcpCallState state,
    IAdminEntityService entities,
    McpRowBudget budget,
    IAdminAuthorization authorization,
    AdminMcpTokenRecheck recheck)
{
    /// <summary>The largest page of <see cref="SearchAsync"/>.</summary>
    public const int MaxPageSize = 50;

    /// <summary>One page of rows; reserves <c>query.PageSize</c> (1 to 50; another size is a tool bug and throws).</summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c>.</exception>
    public async Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(query);
        state.RequireKind(AdminMcpToolKind.Read);
        if (query.PageSize is < 1 or > MaxPageSize)
        {
            throw new InvalidOperationException($"AdminKit MCP: a page has 1 to {MaxPageSize} rows.");
        }

        var lease = await ReserveAsync(entity, query.PageSize, cancellationToken).ConfigureAwait(false);
        AdminEntityPage page;
        try
        {
            page = await entities.SearchAsync(entity, query, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The service returned no row.
            lease.Settle(0);
            throw;
        }

        Settle(lease, entity, [.. page.Rows.Select(r => r.Id)]);
        return page;
    }

    /// <summary>One row with every sensitive value masked (<see cref="AdminSensitiveRead.Never"/>); reserves 1.</summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c>.</exception>
    public Task<AdminEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.RequireKind(AdminMcpToolKind.Read);
        return FindCoreAsync(entity, id, AdminSensitiveRead.Never, cancellationToken);
    }

    /// <summary>
    /// One row with the sensitive values of the UI rule (<see cref="AdminSensitiveRead.AsUi"/>), after the database
    /// re-check of the token; reserves 1. A found row adds the <c>adminkit_mcp.row.reveal</c> entry, which the
    /// filter writes after the tool, fail closed. The opt-in check of the entity is the tool's.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>, <c>token_not_valid</c> or <c>row_budget_exceeded</c>.</exception>
    public async Task<AdminEntityRecord?> RevealAsync(AdminEntity entity, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.RequireKind(AdminMcpToolKind.Read);
        await recheck.EnsureAsync(state, McpTokenUse.Reveal, cancellationToken).ConfigureAwait(false);
        // The revealed row is named by its own entry, not in the read aggregate.
        var record = await FindCoreAsync(entity, id, AdminSensitiveRead.AsUi, cancellationToken, aggregate: false).ConfigureAwait(false);
        if (record is not null)
        {
            state.Reveal(new AdminAuditEntry(McpAuditActions.RowReveal, AdminEntityAudit.TargetType(entity), record.Id, After: new McpCallAfter(state.TokenId, state.Tool, entity.Key)));
        }

        return record;
    }

    private async Task<AdminEntityRecord?> FindCoreAsync(AdminEntity entity, string id, AdminSensitiveRead read, CancellationToken cancellationToken, bool aggregate = true)
    {
        var lease = await ReserveAsync(entity, 1, cancellationToken).ConfigureAwait(false);
        AdminEntityRecord? record;
        try
        {
            record = await entities.FindAsync(entity, id, read, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lease.Settle(0);
            throw;
        }

        Settle(lease, entity, record is null ? [] : [record.Id], aggregate);
        return record;
    }

    private async Task<McpRowLease> ReserveAsync(AdminEntity entity, int maxRows, CancellationToken cancellationToken)
    {
        var lease = await budget.ReserveAsync(authorization, state.TokenId, entity, maxRows, cancellationToken).ConfigureAwait(false);
        state.Track(lease);
        return lease;
    }

    private void Settle(McpRowLease lease, AdminEntity entity, List<string> ids, bool aggregate = true)
    {
        // Charged before the check: more IDs than reserved charge the reservation and throw (a service bug).
        lease.Settle(ids.Count);
        if (aggregate)
        {
            state.Read(entity.Key, ids);
        }
    }
}

/// <summary>
/// The only path of a tool to the entity writes. Each method requires a <see cref="AdminMcpToolKind.Write"/> tool and a
/// token that can write (<see cref="AdminMcpCallState.RequireWrite"/>), then calls <see cref="IAdminEntityService"/>,
/// which checks the permissions and audits the write with <c>via = mcp</c>.
/// </summary>
internal sealed class AdminMcpWrites(AdminMcpCallState state, IAdminEntityService entities)
{
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> CreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.CreateAsync(entity, values, reason, cancellationToken);
    }

    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> UpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.UpdateAsync(entity, id, changes, version, reason, cancellationToken);
    }

    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> DeleteAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.DeleteAsync(entity, id, reason, cancellationToken);
    }

    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> RestoreAsync(AdminEntity entity, string id, string reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.RestoreAsync(entity, id, reason, cancellationToken);
    }
}

/// <summary>
/// The only path of a tool to the audit log: each read adds the IDs of the returned entries to the one
/// <c>adminkit_mcp.tool.call</c> entry of the call, which the filter writes after the tool, fail closed.
/// </summary>
internal sealed class AdminMcpAuditReads(AdminMcpCallState state, IAdminAuditReader reader)
{
    /// <summary>A page of entries.</summary>
    public async Task<AdminAuditPage> ListAsync(AdminAuditPageRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        state.RequireKind(AdminMcpToolKind.AuditRead);
        var page = await reader.ListAsync(request, cancellationToken).ConfigureAwait(false);
        state.EntryIds(page.Items.Select(i => i.Id));
        return page;
    }

    /// <summary>One entry, or null.</summary>
    public async Task<AdminAuditDetail?> GetAsync(long id, CancellationToken cancellationToken)
    {
        state.RequireKind(AdminMcpToolKind.AuditRead);
        var detail = await reader.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (detail is not null)
        {
            state.EntryIds([detail.Entry.Id]);
        }

        return detail;
    }
}
