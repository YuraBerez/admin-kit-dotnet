using System.Reflection;
using AdminKit.FeatureFlags;
using AdminKit.FeatureFlags.Mcp;
using AdminKit.Mcp.Pipeline;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Tests.Architecture;

/// <summary>
/// The boundary scan of the handlers of tool sources: roots are the handlers, never the adapter types. The flags
/// service is trusted by exact method only.
/// </summary>
public sealed class SourceBoundaryTests
{
    private const string Pipeline = "AdminKit.Mcp.Pipeline";
    private const string Tokens = "AdminKit.Mcp.Tokens";

    [Fact]
    public void Every_tool_of_every_registered_source_is_scanned_with_the_rules_of_its_kind()
    {
        var registrations = PipelineBoundaryTests.RegisteredTools();
        var names = new[] { "list_feature_flags", "set_feature_flag", "reset_feature_flag" };
        Assert.All(names, n => Assert.Contains(registrations, r => r.Tool.ProtocolTool.Name == n));

        // The sources of the real packages: each definition has a registration whose scan root is its handler.
        var sources = new FlagsMcpToolSource().Tools;
        Assert.Equal(names.Order(), sources.Select(d => d.Name).Order());
        foreach (var definition in sources)
        {
            var registration = registrations.Single(r => r.Tool.ProtocolTool.Name == definition.Name);
            var kind = definition.Access == AdminMcpToolAccess.Write ? AdminMcpToolKind.Write : AdminMcpToolKind.Read;
            Assert.Equal(kind, registration.Kind);
            Assert.Equal([definition.Handler.Method], registration.Methods);
            Assert.Empty(BoundaryScanner.ScanTool(definition.Handler.Method, kind, SourceBoundary.TrustedFlagsMethods, Pipeline, Tokens));
        }
    }

    [Fact]
    public void The_scan_finds_something_in_the_flag_handlers_when_the_allow_list_is_empty()
    {
        // The scan enters the flags service and finds the database path: the allow-list is what keeps it green.
        Assert.NotEmpty(BoundaryScanner.ScanTool(((Delegate)FlagsMcpTools.SetAsync).Method, AdminMcpToolKind.Write, Pipeline, Tokens));
        Assert.NotEmpty(BoundaryScanner.ScanTool(((Delegate)FlagsMcpTools.ListAsync).Method, AdminMcpToolKind.Read, Pipeline, Tokens));
    }

    [Fact]
    public void A_read_handler_that_calls_a_flags_write_fails_even_with_the_allow_list()
    {
        var set = BoundaryScanner.ScanTool(((Delegate)SourceShapes.ReadSets).Method, AdminMcpToolKind.Read, SourceBoundary.TrustedFlagsMethods);
        var reset = BoundaryScanner.ScanTool(((Delegate)SourceShapes.ReadResets).Method, AdminMcpToolKind.Read, SourceBoundary.TrustedFlagsMethods);
        var write = BoundaryScanner.ScanTool(((Delegate)SourceShapes.ReadSets).Method, AdminMcpToolKind.Write, SourceBoundary.TrustedFlagsMethods);

        Assert.Contains(set, v => v.Member.Contains("FlagsService.SetAsync (a write in a tool that is not a Write tool)", StringComparison.Ordinal));
        Assert.Contains(reset, v => v.Member.Contains("FlagsService.ResetAsync (a write in a tool that is not a Write tool)", StringComparison.Ordinal));
        Assert.Empty(write);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_source_handler_that_writes_the_audit_log_fails(bool write)
    {
        var kind = write ? AdminMcpToolKind.Write : AdminMcpToolKind.Read;
        var direct = BoundaryScanner.ScanTool(((Delegate)SourceShapes.WritesAudit).Method, kind, SourceBoundary.TrustedFlagsMethods, Pipeline, Tokens);
        var inUnit = BoundaryScanner.ScanTool(((Delegate)SourceShapes.WritesAuditInUnitOfWork).Method, kind, SourceBoundary.TrustedFlagsMethods, Pipeline, Tokens);

        Assert.Contains(direct, v => v.Member.Contains("IAdminAuditLog.WriteAsync (an audit write)", StringComparison.Ordinal));
        Assert.Contains(inUnit, v => v.Member.Contains("IAdminAuditLog.WriteAsync (an audit write)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_source_handler_that_reaches_the_database_fails()
    {
        var violations = BoundaryScanner.ScanTool(((Delegate)SourceShapes.TouchesContext).Method, AdminMcpToolKind.Write, SourceBoundary.TrustedFlagsMethods);

        Assert.Contains(violations, v => v.Member.Contains("AdminKitDbContext", StringComparison.Ordinal) || v.Member.Contains("EF Core", StringComparison.Ordinal));
    }

    [Fact]
    public void Trust_is_by_exact_method_not_by_name()
    {
        MethodBase trusted = typeof(StandIn).GetMethod(nameof(StandIn.Audited), [typeof(int), typeof(CancellationToken)])!;

        var exact = BoundaryScanner.ScanTool(((Delegate)SourceShapes.CallsAudited).Method, AdminMcpToolKind.Write, [trusted]);
        var sameName = BoundaryScanner.ScanTool(((Delegate)SourceShapes.CallsOverload).Method, AdminMcpToolKind.Write, [trusted]);
        var none = BoundaryScanner.ScanTool(((Delegate)SourceShapes.CallsAudited).Method, AdminMcpToolKind.Write);

        Assert.Empty(exact);
        Assert.NotEmpty(sameName);
        Assert.NotEmpty(none);
    }

    [Fact]
    public void The_allow_list_holds_the_list_and_the_preview_overloads_only()
    {
        Assert.Equal(
            ["ListAsync", "ResetAsync", "SetAsync"],
            SourceBoundary.TrustedFlagsMethods.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.All(SourceBoundary.TrustedFlagsMethods, m => Assert.Equal(typeof(FlagsService), m.DeclaringType));
        Assert.All(SourceBoundary.TrustedFlagsMethods.Where(m => m.Name != "ListAsync"), m => Assert.Contains(m.GetParameters(), p => p.Name == "preview"));
    }

    [Fact]
    public void The_adapter_types_are_not_scan_roots_of_the_tool_scan()
    {
        var registrations = PipelineBoundaryTests.RegisteredTools();
        var sourceRoots = registrations.SelectMany(r => r.Methods!).Where(m => m.Module.Assembly != typeof(AdminMcpToolRegistration).Assembly).ToList();

        Assert.NotEmpty(sourceRoots);
        Assert.All(sourceRoots, m => Assert.DoesNotContain("AdminKit.Mcp.Sources", m.DeclaringType!.FullName, StringComparison.Ordinal));
        Assert.DoesNotContain(typeof(AdminMcpToolRegistration).Assembly.GetTypes().Where(t => t.Namespace == "AdminKit.Mcp.Tools"), t => t.Name.Contains("Adapter", StringComparison.Ordinal));
    }
}

/// <summary>A stand-in for an audited service: one exact method is trusted, its overload and its sibling are not.</summary>
internal sealed class StandIn
{
    public static Task<int> Audited(int value, CancellationToken cancellationToken) =>
        Task.FromResult(new AdminKit.Data.AdminKitDbContext(null!).AuditEntries.Count() + value);

    public static Task<int> Audited(int value, string text, CancellationToken cancellationToken) =>
        Task.FromResult(new AdminKit.Data.AdminKitDbContext(null!).AuditEntries.Count() + value + text.Length);
}

internal static class SourceShapes
{
    public static async Task<object> ReadSets(AdminMcpToolCall call, CancellationToken cancellationToken) =>
        await call.Services.GetRequiredService<FlagsService>().SetAsync("A:B", "true", null, "r", false, true, cancellationToken);

    public static async Task<object> ReadResets(AdminMcpToolCall call, CancellationToken cancellationToken) =>
        await call.Services.GetRequiredService<FlagsService>().ResetAsync("A:B", null, "r", false, true, cancellationToken);

    public static async Task<object> WritesAudit(AdminMcpToolCall call, CancellationToken cancellationToken)
    {
        await call.Services.GetRequiredService<IAdminAuditLog>().WriteAsync(new AdminAuditEntry("flags.set", "FeatureFlag", "A:B"), cancellationToken);
        return new object();
    }

    public static async Task<object> WritesAuditInUnitOfWork(AdminMcpToolCall call, CancellationToken cancellationToken)
    {
        var log = call.Services.GetRequiredService<IAdminAuditLog>();
        return await call.Services.GetRequiredService<IAdminUnitOfWork>().ExecuteAsync<object>(
            async ct =>
            {
                await log.WriteAsync(new AdminAuditEntry("flags.set", "FeatureFlag", "A:B"), ct);
                return new object();
            },
            cancellationToken);
    }

    public static Task<object> TouchesContext(AdminMcpToolCall call, CancellationToken cancellationToken) =>
        Task.FromResult<object>(call.Services.GetRequiredService<AdminKit.Data.AdminKitDbContext>().AuditEntries.Count());

    public static async Task<object> CallsAudited(AdminMcpToolCall call, CancellationToken cancellationToken) => await StandIn.Audited(1, cancellationToken);

    public static async Task<object> CallsOverload(AdminMcpToolCall call, CancellationToken cancellationToken) => await StandIn.Audited(1, "x", cancellationToken);
}
