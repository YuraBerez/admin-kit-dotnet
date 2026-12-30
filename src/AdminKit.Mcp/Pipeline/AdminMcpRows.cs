using System.Collections.Frozen;
using AdminKit.Audit;
using AdminKit.Entities;
using AdminKit.Mcp.Tokens;
using AdminKit.Modules;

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
    AdminMcpTokenRecheck recheck,
    McpEntityExposure exposure)
{
    /// <summary>The largest page of <see cref="SearchAsync"/>.</summary>
    public const int MaxPageSize = 50;

    /// <summary>The most rows of one child table over MCP.</summary>
    public const int MaxChildRows = 20;

    /// <summary>
    /// One page of rows; reserves <c>query.PageSize</c> (1 to 50; another size is a tool bug and throws). The crossing
    /// columns are <see cref="AdminEntityValues.Masked"/> and the hidden references have no text. Without
    /// <c>SortBy</c>, a crossing default sort column gives key order.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c>.</exception>
    /// <exception cref="InvalidOperationException">The query searches, filters or sorts a crossing column (a tool bug).</exception>
    public async Task<AdminEntityPage> SearchAsync(AdminEntity entity, AdminEntityQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(query);
        state.RequireKind(AdminMcpToolKind.Read);
        if (query.PageSize is < 1 or > MaxPageSize)
        {
            throw new InvalidOperationException($"AdminKit MCP: a page has 1 to {MaxPageSize} rows.");
        }

        var view = exposure.View(entity);
        if ((query.Search is not null && view.SearchRefused)
            || (query.SortBy is { } sort && view.CrossingKeys.Contains(sort))
            || query.Filters.Keys.Any(view.CrossingKeys.Contains))
        {
            throw new InvalidOperationException("AdminKit MCP: a query uses a column that crosses into another entity.");
        }

        if (query.SortBy is null && view.DefaultSortCrosses && !query.KeyOrder)
        {
            query = new AdminEntityQuery
            {
                Search = query.Search,
                Filters = query.Filters,
                SortDescending = query.SortDescending,
                PageIndex = query.PageIndex,
                PageSize = query.PageSize,
                Deleted = query.Deleted,
                KeyOrder = true,
            };
        }

        var lease = await ReserveAsync(entity, query.PageSize, query.PageSize, cancellationToken).ConfigureAwait(false);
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

        lease.Settle(page.Rows.Count);
        state.Read(entity.Key, [.. page.Rows.Select(r => r.Id)]);
        var rows = page.Rows.Select(r => new AdminEntityRow(r.Id, Mask(view, entity.Columns, r.Values))).ToList();
        return new AdminEntityPage(rows, page.TotalCount, page.HasMore);
    }

    /// <summary>One row with every sensitive value masked (<see cref="AdminSensitiveRead.Never"/>); reserves the row and its child rows.</summary>
    /// <exception cref="AdminMcpRefusal"><c>row_budget_exceeded</c>.</exception>
    public Task<McpEntityRecord?> FindAsync(AdminEntity entity, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.RequireKind(AdminMcpToolKind.Read);
        return FindCoreAsync(entity, id, AdminSensitiveRead.Never, cancellationToken);
    }

    /// <summary>
    /// The options of a select member for <c>describe_entity</c>: the allowed values, through the service (the read
    /// permission, a source in its own scope with the entity timeout). It reads no row and reserves nothing.
    /// </summary>
    /// <exception cref="AdminEntityException">The source failed or did not answer in time.</exception>
    public Task<IReadOnlyList<AdminEntityChoice>> ChoicesAsync(AdminEntity entity, AdminEntityMember member, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(member);
        state.RequireKind(AdminMcpToolKind.Read);
        return entities.ChoicesAsync(entity, member, cancellationToken);
    }

    /// <summary>
    /// One row with the sensitive values of the UI rule (<see cref="AdminSensitiveRead.AsUi"/>), after the database
    /// re-check of the token; reserves the row and its child rows. When an own sensitive value of the row is not masked
    /// (<see cref="McpEntityRecord.Revealed"/>), it adds the <c>adminkit_mcp.row.reveal</c> entry, which the filter
    /// writes after the tool, fail closed; else the row goes to the read aggregate. The opt-in check of the entity is
    /// the tool's. Crossing members and child values stay masked.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>, <c>token_not_valid</c> or <c>row_budget_exceeded</c>.</exception>
    public async Task<McpEntityRecord?> RevealAsync(AdminEntity entity, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.RequireKind(AdminMcpToolKind.Read);
        await recheck.EnsureAsync(state, McpTokenUse.Reveal, cancellationToken).ConfigureAwait(false);
        return await FindCoreAsync(entity, id, AdminSensitiveRead.AsUi, cancellationToken).ConfigureAwait(false);
    }

    private async Task<McpEntityRecord?> FindCoreAsync(AdminEntity entity, string id, AdminSensitiveRead read, CancellationToken cancellationToken)
    {
        var view = exposure.View(entity);

        // The child tables that the admin may see: a registered child type that is not excluded, readable on every registration.
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in view.Children.Where(c => !c.StaticallyOmitted))
        {
            var readable = true;
            foreach (var registration in child.Registrations)
            {
                readable &= await authorization.HasPermissionAsync(registration.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
            }

            if (readable)
            {
                kept.Add(child.Key);
            }
        }

        // Before the read, so parallel calls cannot overspend: the row, and the child rows that fit.
        var lease = await ReserveAsync(entity, 1, 1 + (MaxChildRows * kept.Count), cancellationToken).ConfigureAwait(false);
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

        if (record is null)
        {
            lease.Settle(0);
            return null;
        }

        var left = lease.MaxRows - 1;
        var childRows = 0;
        var tables = new List<McpChildTable>();
        foreach (var loaded in record.Children.Where(c => kept.Contains(c.Set.Key)))
        {
            var masked = view.Child(loaded.Set.Key)!.MaskedColumns;
            var capped = Math.Min(loaded.Rows.Count, MaxChildRows);
            var given = Math.Min(capped, left);
            left -= given;
            childRows += given;
            var rows = loaded.Rows.Take(given)
                .Select(r => (IReadOnlyList<object?>)[.. r.Select((v, i) => masked.Contains(loaded.Set.Columns[i].Key) ? AdminEntityValues.Masked : v)])
                .ToList();
            var omitted = loaded.Rows.Count - given;
            var truncated = omitted > 0 || loaded.More;
            var reason = !truncated ? null : given < capped ? McpChildTable.RowBudget : McpChildTable.TableLimit;
            tables.Add(new McpChildTable(loaded.Set, rows, truncated, omitted, loaded.More, reason));
        }

        lease.Settle(1 + childRows);
        var values = Mask(view, entity.DetailMembers, record.Values);
        var revealed = read == AdminSensitiveRead.AsUi
            && entity.DetailMembers.Where((m, i) => view.Revealable(m) && !ReferenceEquals(values[i], AdminEntityValues.Masked)).Any();
        if (revealed)
        {
            // The revealed row is named by its own entry, not in the read aggregate; its child rows are.
            state.Reveal(new AdminAuditEntry(McpAuditActions.RowReveal, AdminEntityAudit.TargetType(entity), record.Id, After: new McpCallAfter(state.TokenId, state.Tool, entity.Key)));
            if (childRows > 0)
            {
                state.Read(entity.Key, [], childRows);
            }
        }
        else
        {
            state.Read(entity.Key, [record.Id], childRows);
        }

        return new McpEntityRecord(record.Id, view.TitleCrosses ? null : record.Title, values, tables, record.Version, revealed);
    }

    /// <summary>The values with the crossing members masked and the hidden references without text.</summary>
    private static List<object?> Mask(McpEntityView view, IReadOnlyList<AdminEntityMember> members, IReadOnlyList<object?> values)
    {
        var result = new List<object?>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            var member = members[i];
            var value = values[i];
            if (view.CrossingKeys.Contains(member.Key))
            {
                value = AdminEntityValues.Masked;
            }
            else if (value is AdminEntityDisplay display && member.Reference is { } reference && view.HiddenReferences.Contains(reference))
            {
                value = new AdminEntityDisplay(display.Key, null, Hidden: true);
            }

            result.Add(value);
        }

        return result;
    }

    private async Task<McpRowLease> ReserveAsync(AdminEntity entity, int minRows, int maxRows, CancellationToken cancellationToken)
    {
        var lease = await budget.ReserveAsync(authorization, state.TokenId, entity, minRows, maxRows, cancellationToken).ConfigureAwait(false);
        state.Track(lease);
        return lease;
    }
}

/// <summary>One row over MCP: the values of the detail members (masked over MCP), the title, the child tables that fit and the version.</summary>
/// <param name="Id">The key as invariant text.</param>
/// <param name="Title">The title, or null (no title, or it crosses).</param>
/// <param name="Values">The values of <see cref="AdminEntity.DetailMembers"/>.</param>
/// <param name="Children">The child tables that the admin may see, in the order of the entity.</param>
/// <param name="Version">The concurrency token values, or null.</param>
/// <param name="Revealed">True when an own sensitive value of the row is not masked (a reveal entry is written).</param>
internal sealed record McpEntityRecord(string Id, string? Title, IReadOnlyList<object?> Values, IReadOnlyList<McpChildTable> Children, IReadOnlyList<object?>? Version, bool Revealed);

/// <summary>One child table over MCP.</summary>
/// <param name="Set">The child table.</param>
/// <param name="Rows">The returned rows (values in column order; masked columns are <see cref="AdminEntityValues.Masked"/>).</param>
/// <param name="Truncated">True when a loaded row is not returned or the core reports more rows.</param>
/// <param name="RowsOmitted">The loaded rows that are not returned (a lower bound when <paramref name="More"/>).</param>
/// <param name="More">True when the collection has more rows than the core loads (200).</param>
/// <param name="Reason"><see cref="RowBudget"/>, <see cref="TableLimit"/>, or null when not truncated.</param>
internal sealed record McpChildTable(AdminEntityChildSet Set, IReadOnlyList<IReadOnlyList<object?>> Rows, bool Truncated, int RowsOmitted, bool More, string? Reason)
{
    public const string RowBudget = "row_budget";
    public const string TableLimit = "table_limit";
}

/// <summary>
/// The only path of a tool to the entity writes (ADR-0024, amendment "entity write tools"). Each method requires a
/// <see cref="AdminMcpToolKind.Write"/> tool and a token that can write (<see cref="AdminMcpCallState.RequireWrite"/>),
/// then calls <see cref="IAdminEntityService"/> (the form path) or <see cref="AdminActionRunner"/> (the action bar
/// path, also the built-in delete and restore), which check the permissions and audit the write with <c>via = mcp</c>.
/// No method returns host text: an action run is reduced to its status and a fixed code.
/// </summary>
internal sealed class AdminMcpWrites(
    AdminMcpCallState state,
    IAdminEntityService entities,
    IAdminAuthorization authorization,
    AdminModuleCatalog modules,
    AdminActionRunner runner,
    McpEntityExposure exposure,
    IServiceProvider services)
{
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> CreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.CreateAsync(entity, values, reason, cancellationToken);
    }

    /// <summary>The create without the save and the audit (<see cref="IAdminEntityService.PreviewCreateAsync"/>).</summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> PreviewCreateAsync(AdminEntity entity, IReadOnlyDictionary<string, object?> values, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.PreviewCreateAsync(entity, values, reason, cancellationToken);
    }

    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> UpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.UpdateAsync(entity, id, changes, version, reason, cancellationToken);
    }

    /// <summary>The update without the save and the audit (<see cref="IAdminEntityService.PreviewUpdateAsync"/>).</summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<AdminEntityWriteResult> PreviewUpdateAsync(AdminEntity entity, string id, IReadOnlyDictionary<string, object?> changes, IReadOnlyList<object?>? version, string? reason, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.PreviewUpdateAsync(entity, id, changes, version, reason, cancellationToken);
    }

    /// <summary>
    /// The scope check of a foreign key value: the admin needs <c>entities.&lt;target&gt;.read</c> (else it throws),
    /// and the row must be in the base scope of the target (another tenant's row is not).
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    /// <exception cref="AdminForbiddenException">The admin may not read the target.</exception>
    public async Task<bool> ReferenceInScopeAsync(AdminEntity target, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        state.RequireWrite();
        await authorization.EnsurePermissionAsync(target.Permission(AdminEntityVerbs.Read), cancellationToken).ConfigureAwait(false);
        return await entities.InScopeAsync(target, id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The keys of <paramref name="keys"/> that the base scope (<c>e.Query</c>) reads for this admin now: the scope is
    /// applied to the context of the request (no query runs) and walked. All keys when the walk cannot read it (unless
    /// the entity trusts its handler), and always when host code or a delegate in it gets the whole row.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public IReadOnlyList<string> ScopeReads(AdminEntity entity, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(keys);
        state.RequireWrite();
        var view = exposure.View(entity);
        if (entity.ScopeExpression(services) is not { } expression)
        {
            return [];
        }

        var reads = McpFilterReads.Collect(entity.EntityType, [expression], view.Writes.Navigations);
        // TrustHandler() waives the fallback, but not the whole row given to host code (as at start).
        var all = (reads.Unreadable && !view.Writes.TrustsHandler) || reads.WholeRow;
        return [.. keys.Where(k => all || entity.Field(k) is not { Path: [var first, ..] } || reads.Names.Contains(first.Name))];
    }

    /// <summary>The scope guard of an action target (a deleted row for a restore, which needs <c>.delete</c>).</summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public Task<bool> InScopeAsync(AdminEntity entity, string id, bool deleted, CancellationToken cancellationToken)
    {
        state.RequireWrite();
        return entities.InScopeAsync(entity, id, deleted, cancellationToken);
    }

    /// <summary>
    /// Runs the action through the runner, with the method of its scope: a <see cref="AdminActionScope.Row"/> action on
    /// one ID with <c>RunAsync</c>, else <c>RunBulkAsync</c>. The tool checked the ID count of the scope before.
    /// </summary>
    /// <exception cref="AdminMcpRefusal"><c>read_only_token</c>.</exception>
    public async Task<IReadOnlyList<McpActionRun>> RunActionAsync(AdminEntity entity, string actionId, IReadOnlyList<string> ids, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(ids);
        state.RequireWrite();
        var action = modules.FindAction(actionId) ?? throw new InvalidOperationException($"AdminKit MCP: the action '{actionId}' is not in the catalog.");
        var targets = ids.Select(id => new AdminEntityRef(entity.Key, id)).ToList();
        if (ids.Count == 1 && action.Action.Scope.HasFlag(AdminActionScope.Row))
        {
            var run = await runner.RunAsync(actionId, targets[0], reason, cancellationToken).ConfigureAwait(false);
            return [Map(ids[0], run)];
        }

        var bulk = await runner.RunBulkAsync(actionId, targets, reason, cancellationToken).ConfigureAwait(false);
        if (bulk.Refusal != AdminActionRefusal.None)
        {
            return [.. ids.Select(id => new McpActionRun(id, McpActionRun.Refused, Snake(bulk.Refusal)))];
        }

        var result = new List<McpActionRun>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            result.Add(i < bulk.Runs.Count ? Map(ids[i], bulk.Runs[i]) : new McpActionRun(ids[i], McpActionRun.NotRun, null));
        }

        return result;
    }

    /// <summary>Adds the write to the call entry of the pipeline: the entity, the row IDs, the status and the preview flag.</summary>
    public void Record(AdminEntity entity, IReadOnlyList<string> ids, string status, bool preview)
    {
        ArgumentNullException.ThrowIfNull(entity);
        state.Wrote(entity.Key, ids, status, preview);
    }

    // The fixed codes of the AdminKit texts of a failed run; any other text (a module or host text) gives no code.
    private static readonly FrozenDictionary<string, string> FailureCodes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["EntityWriteNotFound"] = "not_found",
        ["EntityWriteInUse"] = "in_use",
        ["EntityWriteConflict"] = "conflict",
        ["EntityWriteDuplicate"] = "duplicate",
        ["EntityWriteInvalid"] = "invalid",
        ["EntityWriteRejected"] = "rejected",
        ["EntityWriteTimeout"] = AdminMcpErrorCodes.ServiceError,
        ["EntityWriteFailed"] = AdminMcpErrorCodes.ServiceError,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static McpActionRun Map(string id, AdminActionRun run) => run.Status switch
    {
        AdminActionStatus.Succeeded => new McpActionRun(id, McpActionRun.Succeeded, null),
        AdminActionStatus.Failed => new McpActionRun(id, McpActionRun.Failed, run.Message is { } m && FailureCodes.TryGetValue(m, out var code) ? code : null),
        AdminActionStatus.Error => new McpActionRun(id, McpActionRun.Failed, AdminMcpErrorCodes.ServiceError),
        AdminActionStatus.Refused => new McpActionRun(id, McpActionRun.Refused, Snake(run.Refusal)),
        AdminActionStatus.Forbidden => new McpActionRun(id, McpActionRun.Denied, run.Forbidden == AdminForbiddenReason.MfaRequired ? AdminMcpErrorCodes.MfaRequired : AdminMcpErrorCodes.MissingPermission),
        _ => new McpActionRun(id, McpActionRun.Failed, null),
    };

    private static string Snake(AdminActionRefusal refusal) => AdminEntityExpressions.SnakeCase(refusal.ToString());
}

/// <summary>The outcome of an action for one ID over MCP: a status and a fixed code, never a text.</summary>
/// <param name="Id">The row ID.</param>
/// <param name="Status"><see cref="Succeeded"/>, <see cref="Failed"/>, <see cref="Refused"/>, <see cref="Denied"/> or <see cref="NotRun"/>.</param>
/// <param name="Code">A fixed code, or null.</param>
internal sealed record McpActionRun(string Id, string Status, string? Code)
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Refused = "refused";
    public const string Denied = "denied";
    public const string NotRun = "not_run";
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
