using System.Runtime.ExceptionServices;
using System.Security.Claims;
using AdminKit.Authorization;
using AdminKit.Mcp.Tokens;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Pipeline;

/// <summary>
/// The call-tool filter of the pipeline, after the isolation guard (ADR-0024, amendment "request pipeline"):
/// principal, call state, kind, read gate, read-only gate, write limit, database re-check, the tool; then, in
/// this order, the open leases settle, the audit is written and the envelope is made. A refusal or an error is
/// a tool error with a fixed text; a client cancel and an <see cref="McpProtocolException"/> are audited and
/// thrown again.
/// </summary>
internal sealed partial class AdminMcpCallFilter(
    AdminMcpTools tools,
    McpCallLimits limits,
    McpAuditBuffer buffer,
    McpAuditHealth health,
    TimeProvider time,
    ILogger<AdminMcpCallFilter> logger)
{
    /// <summary>The longest wait for the audit entry of a canceled call.</summary>
    public static readonly TimeSpan CancelAuditTimeout = TimeSpan.FromSeconds(5);

    public McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        (request, cancellationToken) => HandleAsync(request, next, cancellationToken);

    private async ValueTask<CallToolResult> HandleAsync(
        RequestContext<CallToolRequestParams> request,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken cancellationToken)
    {
        var services = request.Services ?? throw new InvalidOperationException("AdminKit MCP: the request has no services.");
        var state = services.GetRequiredService<AdminMcpCallState>();
        if (tools.Registration(request.Params?.Name) is not { } registration)
        {
            AuditUnknown(request);
            throw new McpProtocolException("Unknown tool", McpErrorCode.InvalidParams);
        }

        var toolName = registration.Tool.ProtocolTool.Name;
        CallToolResult? result = null;
        string? code = null;
        Exception? rethrow = null;
        var succeeded = false;
        try
        {
            Start(state, request.User, toolName, registration.Kind);
            if (registration.Kind == AdminMcpToolKind.Read && buffer.Overdue)
            {
                LogReadGate(logger, toolName);
                throw new AdminMcpRefusal(AdminMcpErrorCodes.ServiceError);
            }

            if (registration.Kind == AdminMcpToolKind.Write)
            {
                if (state.ReadOnly)
                {
                    throw new AdminMcpRefusal(AdminMcpErrorCodes.ReadOnlyToken);
                }
            }

            // The rule of tools/list also at call time: a client can call a hidden tool by its name.
            if (!await ListedAsync(registration, ListContext(services, state.User), cancellationToken).ConfigureAwait(false))
            {
                throw new AdminMcpRefusal(AdminMcpErrorCodes.ToolUnavailable);
            }

            if (registration.Kind == AdminMcpToolKind.Write)
            {
                if (!limits.TryWrite(state.TokenId, out var wait))
                {
                    var context = services.GetRequiredService<IAdminContext>();
                    buffer.AddDenied(state.TokenId, context.Actor, context.RemoteIp, context.CorrelationId, http429: false);
                    throw AdminMcpRefusal.RateLimited(wait);
                }

                await services.GetRequiredService<AdminMcpTokenRecheck>().EnsureAsync(state, McpTokenUse.Write, cancellationToken).ConfigureAwait(false);
            }

            result = await next(request, cancellationToken).ConfigureAwait(false);
            succeeded = true;
        }
        catch (AdminMcpRefusal refusal)
        {
            code = refusal.Code;
            result = AdminMcpResult.Error(refusal);
        }
        catch (AdminForbiddenException forbidden)
        {
            code = forbidden.Reason == AdminForbiddenReason.MfaRequired ? AdminMcpErrorCodes.MfaRequired : AdminMcpErrorCodes.MissingPermission;
            result = AdminMcpResult.Error(new AdminMcpRefusal(code));
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            code = "canceled";
            rethrow = ex;
        }
        catch (McpProtocolException ex)
        {
            code = "protocol_error";
            rethrow = ex;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogToolFailed(logger, toolName, ex);
            code = AdminMcpErrorCodes.ServiceError;
            result = AdminMcpResult.Error(new AdminMcpRefusal(AdminMcpErrorCodes.ServiceError));
        }
        finally
        {
            if (state.SettleOpen(succeeded) > 0 && succeeded)
            {
                LogOpenLease(logger, toolName);
            }
        }

        if (rethrow is not null)
        {
            using var timeout = new CancellationTokenSource(CancelAuditTimeout, time);
            await WriteFailedAsync(services, state, toolName, code!, timeout.Token).ConfigureAwait(false);
            ExceptionDispatchInfo.Throw(rethrow);
        }

        if (!succeeded)
        {
            // A write-limit refusal is in the denied aggregate, not an entry of its own.
            if (code != AdminMcpErrorCodes.RateLimited)
            {
                await WriteFailedAsync(services, state, toolName, code!, cancellationToken).ConfigureAwait(false);
            }

            return result!;
        }

        return await AuditSuccessAsync(services, state, registration, result!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Counts a call of a tool name that the server does not have in the aggregate of the minute (a probing client
    /// cannot flood the audit table). The entry has the fixed tool <c>unknown</c>, never the client's name. It
    /// never throws: the client gets the protocol error in every case.
    /// </summary>
    internal void AuditUnknown(RequestContext<CallToolRequestParams> request)
    {
        try
        {
            var context = request.Services!.GetRequiredService<IAdminContext>();
            buffer.AddUnknown(McpCallLimits.TokenIdOf(request.User) ?? Guid.Empty, context.Actor, context.RemoteIp, context.CorrelationId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogUnknownAuditFailed(logger, ex.GetType().Name);
        }
    }

    /// <summary>The list rule of the tool for the caller: a write tool with no rule is never listed (fail closed).</summary>
    internal static async ValueTask<bool> ListedAsync(AdminMcpToolRegistration registration, AdminMcpListContext context, CancellationToken cancellationToken) =>
        registration.IsListed is { } rule
            ? await rule(context, cancellationToken).ConfigureAwait(false)
            : registration.Kind != AdminMcpToolKind.Write;

    /// <summary>The list context of the request scope.</summary>
    private static AdminMcpListContext ListContext(IServiceProvider services, ClaimsPrincipal user) =>
        new(services.GetRequiredService<AdminMcpOptions>(), services.GetRequiredService<AdminAuthorization>(), user, services.GetService<AdminKit.Modules.AdminModuleCatalog>());

    private static void Start(AdminMcpCallState state, ClaimsPrincipal? user, string tool, AdminMcpToolKind kind)
    {
        if (AdminSessionClaims.AdminIdentity(user) is not { } identity
            || McpCallLimits.TokenIdOf(user) is not { } tokenId
            || !Guid.TryParse(identity.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var adminId))
        {
            throw new AdminMcpRefusal(AdminMcpErrorCodes.TokenNotValid);
        }

        state.Start(tokenId, adminId, user!, tool, kind);
    }

    private async Task<CallToolResult> AuditSuccessAsync(IServiceProvider services, AdminMcpCallState state, AdminMcpToolRegistration registration, CallToolResult result, CancellationToken cancellationToken)
    {
        var tool = registration.Tool.ProtocolTool.Name;
        var reveals = state.Reveals;
        switch (registration.Kind)
        {
            case AdminMcpToolKind.Write:
                // The write is committed: a failed entry only logs, so the agent does not repeat it.
                if (!await TryWriteAsync(services, [CallEntry(state, tool, null)], cancellationToken).ConfigureAwait(false))
                {
                    LogWriteAuditFailed(logger, tool);
                }

                return result;
            case AdminMcpToolKind.AuditRead:
                return await TryWriteAsync(services, [CallEntry(state, tool, state.AuditEntryIds)], cancellationToken).ConfigureAwait(false)
                    ? result
                    : FailClosed(tool);
            default:
                if (reveals.Count > 0 && !await TryWriteAsync(services, reveals, cancellationToken).ConfigureAwait(false))
                {
                    return FailClosed(tool);
                }

                // The other rows of the call go to the aggregate also when it revealed a row (the revealed row has its own entry).
                var context = services.GetRequiredService<IAdminContext>();
                var reads = state.Reads;
                if (reads.Count == 0 && reveals.Count == 0)
                {
                    buffer.AddRead(state.TokenId, context.Actor, context.RemoteIp, context.CorrelationId, tool, null, []);
                }

                foreach (var (entity, ids) in reads)
                {
                    buffer.AddRead(state.TokenId, context.Actor, context.RemoteIp, context.CorrelationId, tool, entity, ids, state.ExtraRows(entity));
                }

                return result;
        }
    }

    private CallToolResult FailClosed(string tool)
    {
        LogFailClosed(logger, tool);
        return AdminMcpResult.Error(new AdminMcpRefusal(AdminMcpErrorCodes.ServiceError));
    }

    private static AdminAuditEntry CallEntry(AdminMcpCallState state, string tool, IReadOnlyList<long>? entryIds) =>
        state.Write is { } write
            ? new(McpAuditActions.ToolCall, McpAuditActions.ToolTarget, tool, After: new McpCallAfter(state.TokenId, tool, write.Entity, entryIds, write.Ids, write.Status, write.Preview))
            : new(McpAuditActions.ToolCall, McpAuditActions.ToolTarget, tool, After: new McpCallAfter(state.TokenId, tool, EntryIds: entryIds));

    private async Task WriteFailedAsync(IServiceProvider services, AdminMcpCallState state, string tool, string code, CancellationToken cancellationToken)
    {
        Guid? tokenId = state.TokenId == Guid.Empty ? null : state.TokenId;
        var entry = new AdminAuditEntry(McpAuditActions.ToolCall, McpAuditActions.ToolTarget, tool, After: new McpCallAfter(tokenId, tool), Reason: code)
        {
            Outcome = AdminAuditOutcome.Failed,
        };
        if (!await TryWriteAsync(services, [entry], cancellationToken).ConfigureAwait(false))
        {
            LogFailedAuditFailed(logger, tool, code);
        }
    }

    private async Task<bool> TryWriteAsync(IServiceProvider services, IReadOnlyList<AdminAuditEntry> entries, CancellationToken cancellationToken)
    {
        try
        {
            var log = services.GetRequiredService<IAdminAuditLog>();
            await services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync(
                async ct =>
                {
                    foreach (var entry in entries)
                    {
                        await log.WriteAsync(entry, ct).ConfigureAwait(false);
                    }

                    return true;
                },
                cancellationToken).ConfigureAwait(false);
            health.Succeeded();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogAuditException(logger, ex.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(EventId = 2501, Level = LogLevel.Error, Message = "The MCP tool {Tool} failed.")]
    private static partial void LogToolFailed(ILogger logger, string tool, Exception exception);

    [LoggerMessage(EventId = 2502, Level = LogLevel.Error, Message = "The MCP tool {Tool} returned with a row lease that its helper did not settle. The lease is charged in full.")]
    private static partial void LogOpenLease(ILogger logger, string tool);

    [LoggerMessage(EventId = 2503, Level = LogLevel.Error, Message = "AdminKit could not write the audit entry of the MCP tool {Tool}, so the call returns no data.")]
    private static partial void LogFailClosed(ILogger logger, string tool);

    [LoggerMessage(EventId = 2504, Level = LogLevel.Error, Message = "AdminKit could not write the audit entry of the MCP write tool {Tool}. The write is committed; the result is returned.")]
    private static partial void LogWriteAuditFailed(ILogger logger, string tool);

    [LoggerMessage(EventId = 2505, Level = LogLevel.Error, Message = "AdminKit could not write the audit entry of the refused or failed MCP call {Tool} ({Code}).")]
    private static partial void LogFailedAuditFailed(ILogger logger, string tool, string code);

    [LoggerMessage(EventId = 2506, Level = LogLevel.Warning, Message = "An MCP audit write failed ({Error}).")]
    private static partial void LogAuditException(ILogger logger, string error);

    [LoggerMessage(EventId = 2508, Level = LogLevel.Warning, Message = "AdminKit could not count an MCP call of an unknown tool name in the audit ({Error}).")]
    private static partial void LogUnknownAuditFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2507, Level = LogLevel.Error, Message = "The MCP read tool {Tool} is refused: an aggregated audit minute is not written 60 seconds after its end.")]
    private static partial void LogReadGate(ILogger logger, string tool);
}

/// <summary>
/// What a tool's <see cref="AdminMcpToolRegistration.IsListed"/> gets: the opt-ins of the host, the token principal
/// and <see cref="MayUseAsync"/>. The rule is the same for <c>tools/list</c> and for a call by name.
/// </summary>
internal sealed class AdminMcpListContext(AdminMcpOptions options, AdminAuthorization authorization, ClaimsPrincipal user, AdminKit.Modules.AdminModuleCatalog? modules = null)
{
    /// <summary>The MCP options (the opt-ins).</summary>
    public AdminMcpOptions Options { get; } = options;

    /// <summary>The module catalog (the permission of an action), or null.</summary>
    public AdminKit.Modules.AdminModuleCatalog? Modules { get; } = modules;

    /// <summary>The token principal.</summary>
    public ClaimsPrincipal User { get; } = user;

    /// <summary>
    /// True when the admin has <paramref name="permission"/>, also when only the MFA window is missing: the tool
    /// then shows, and the call reaches the permission check, which answers <c>mfa_required</c>. Only a missing
    /// permission hides the tool.
    /// </summary>
    public async ValueTask<bool> MayUseAsync(string permission, CancellationToken cancellationToken)
    {
        var reason = await authorization.CheckAsync(permission, cancellationToken).ConfigureAwait(false);
        return reason is null or AdminForbiddenReason.MfaRequired;
    }
}

/// <summary>
/// The list-tools filter: removes every write tool for a read-only token, a write tool with no
/// <see cref="AdminMcpToolRegistration.IsListed"/>, and a tool whose rule returns false.
/// </summary>
internal sealed class AdminMcpListToolsFilter(AdminMcpTools tools)
{
    public McpRequestHandler<ListToolsRequestParams, ListToolsResult> Filter(McpRequestHandler<ListToolsRequestParams, ListToolsResult> next) =>
        async (request, cancellationToken) =>
        {
            var result = await next(request, cancellationToken).ConfigureAwait(false);
            var user = request.User ?? new ClaimsPrincipal();
            var readOnly = user.HasClaim(c => c.Type == AdminMcpClaims.ReadOnly);
            var services = request.Services ?? throw new InvalidOperationException("AdminKit MCP: the request has no services.");
            var context = new AdminMcpListContext(services.GetRequiredService<AdminMcpOptions>(), services.GetRequiredService<AdminAuthorization>(), user, services.GetService<AdminKit.Modules.AdminModuleCatalog>());
            var kept = new List<Tool>(result.Tools.Count);
            foreach (var tool in result.Tools)
            {
                if (tools.Registration(tool.Name) is not { } registration)
                {
                    continue;
                }

                if ((registration.Kind == AdminMcpToolKind.Write && readOnly)
                    || !await AdminMcpCallFilter.ListedAsync(registration, context, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                kept.Add(tool);
            }

            result.Tools = kept;
            return result;
        };
}
