using System.Reflection;
using AdminKit.Audit;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using AdminKit.Mcp.Tests.Architecture.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Mcp.Tests.Architecture;

/// <summary>
/// A tool reads rows only through <see cref="AdminMcpRows"/> and the audit log only through
/// <see cref="AdminMcpAuditReads"/> (ADR-0024, D5, D8). The scan reads the IL of the tool types: the namespace
/// <c>AdminKit.Mcp.Tools</c> and the declaring type of every registered tool. A call through another assembly
/// is left for the review.
/// </summary>
public sealed class PipelineBoundaryTests
{
    public const string ToolsNamespace = "AdminKit.Mcp.Tools";
    private const string PipelineNamespace = "AdminKit.Mcp.Pipeline";
    private const string TokensNamespace = "AdminKit.Mcp.Tokens";

    private static readonly Assembly Package = typeof(AdminMcpRows).Assembly;

    [Fact]
    public void No_tool_type_of_the_package_reads_rows_or_the_audit_log_outside_the_pipeline_helpers()
    {
        var registrations = RegisteredTools();
        var tools = Package.GetTypes().Where(t => t.Namespace?.StartsWith(ToolsNamespace, StringComparison.Ordinal) == true)
            .Concat(registrations.SelectMany(r => r.Methods ?? []).Where(m => m.Module.Assembly == Package).Select(m => m.DeclaringType).OfType<Type>())
            .ToList();

        // Each type with its outermost type and every nested and compiler type; then each tool with the rules of its kind.
        var violations = BoundaryScanner.Scan(tools, Package, PipelineNamespace, TokensNamespace)
            .Concat(registrations.SelectMany(r => r.Methods!.SelectMany(m => BoundaryScanner.ScanTool(m, r.Kind, SourceBoundary.TrustedFlagsMethods, PipelineNamespace, TokensNamespace))))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
        Assert.All(registrations, r => Assert.NotEmpty(r.Methods!));
    }

    [Fact]
    public void A_tool_made_from_a_lambda_is_scanned_through_its_compiler_type()
    {
        var registration = LambdaToolShape.Create();

        Assert.True(registration.Method!.DeclaringType!.IsNested);
        Assert.Contains(BoundaryScanner.Scan([registration.Method.DeclaringType]), v => v.Member.StartsWith("IAdminEntityService.SearchAsync", StringComparison.Ordinal));
        Assert.Contains(BoundaryScanner.ScanTool(registration.Method, registration.Kind), v => v.Member.StartsWith("IAdminEntityService.SearchAsync", StringComparison.Ordinal));
        Assert.Equal(typeof(LambdaToolShape), BoundaryScanner.Outermost(registration.Method.DeclaringType));
    }

    [Fact]
    public void A_write_in_a_tool_that_is_not_registered_as_a_write_fails_the_scan()
    {
        var helper = MisregisteredWriteShape.ThroughHelper();
        var service = MisregisteredWriteShape.ThroughService();
        var write = MisregisteredWriteShape.AsWrite();

        Assert.Contains(BoundaryScanner.ScanTool(helper.Method!, helper.Kind), v => v.Member.StartsWith("AdminMcpWrites.UpdateAsync", StringComparison.Ordinal));
        Assert.Contains(BoundaryScanner.ScanTool(service.Method!, service.Kind), v => v.Member.Contains("DeleteAsync (a write in a tool that is not a Write tool)", StringComparison.Ordinal));
        Assert.Empty(BoundaryScanner.ScanTool(write.Method!, write.Kind));
    }

    [Fact]
    public void A_preview_or_the_deleted_scope_guard_in_a_read_tool_fails_the_scan()
    {
        var helper = PreviewAsReadShape.ThroughHelper();
        var service = PreviewAsReadShape.ThroughService();

        Assert.Contains(BoundaryScanner.ScanTool(helper.Method!, helper.Kind), v => v.Member.StartsWith("AdminMcpWrites.PreviewCreateAsync", StringComparison.Ordinal));
        var violations = BoundaryScanner.ScanTool(service.Method!, service.Kind);
        Assert.Contains(violations, v => v.Member.Contains("PreviewUpdateAsync (a write in a tool that is not a Write tool)", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Member.Contains("InScopeAsync(deleted) (a write in a tool that is not a Write tool)", StringComparison.Ordinal));
    }

    [Fact]
    public void The_write_tools_are_scanned_as_write_tools_and_reach_the_writes_only_through_the_helper()
    {
        var registrations = RegisteredTools();
        var writes = registrations.Where(r => BoundaryScanner.Outermost(r.Method!.DeclaringType!) == typeof(AdminKit.Mcp.Tools.EntityWriteTools)).ToList();

        Assert.Equal(3, writes.Count);
        Assert.All(writes, w => Assert.Equal(AdminMcpToolKind.Write, w.Kind));
        Assert.All(writes, w => Assert.Empty(BoundaryScanner.ScanTool(w.Method!, w.Kind, PipelineNamespace, TokensNamespace)));
        Assert.All(registrations.Where(r => r.Kind == AdminMcpToolKind.Read), r => Assert.DoesNotContain(BoundaryScanner.ScanTool(r.Method!, r.Kind, PipelineNamespace, TokensNamespace), v => v.Member.Contains("Preview", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(typeof(AsyncShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(ClosureShape), "QueryAsync")]
    [InlineData(typeof(StaticLambdaShape), "IAdminEntityService.FindAsync")]
    [InlineData(typeof(LocalFunctionShape), "IAdminAuditReader.GetAsync")]
    [InlineData(typeof(MethodGroupShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(MethodGroupShape), "AsNoTracking")]
    [InlineData(typeof(GenericShape<>), "AsNoTracking")]
    [InlineData(typeof(ExpressionShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(ReflectionShape), "GetMethod")]
    [InlineData(typeof(ReflectionShape), "Invoke")]
    [InlineData(typeof(DynamicShape), "(dynamic)")]
    [InlineData(typeof(UnsafeAccessorShape), "[UnsafeAccessor]")]
    [InlineData(typeof(AuditAfterShape), "get_AuditAfter")]
    [InlineData(typeof(ContextShape), "AdminKitDbContext")]
    [InlineData(typeof(AuditReaderToolShape), "IAdminAuditReader.ListAsync")]
    [InlineData(typeof(AuditWriterToolShape), "AdminAuditWriter.WriteAsync")]
    [InlineData(typeof(FactoryToolShape), "AdminDbContextFactory")]
    [InlineData(typeof(DirectWriteShape), "CreateAsync (a direct entity read)")]
    [InlineData(typeof(ConcreteServiceShape), "AdminEntityService.FindAsync")]
    [InlineData(typeof(FollowedShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(ExpressionByNameShape), "Expression.Call")]
    [InlineData(typeof(ExpressionByNameShape), "Compile")]
    [InlineData(typeof(RuntimeMethodShape), "GetRuntimeMethod")]
    [InlineData(typeof(RuntimeMethodShape), "Compile")]
    [InlineData(typeof(GetMemberShape), "GetMember")]
    [InlineData(typeof(PropertyValueShape), "GetProperty")]
    [InlineData(typeof(PropertyValueShape), "GetValue")]
    [InlineData(typeof(DirectServiceWriteShape), "IAdminEntityService.UpdateAsync")]
    [InlineData(typeof(LambdaToolShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(InterfaceDispatchShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(VirtualDispatchShape), "IAdminEntityService.FindAsync")]
    [InlineData(typeof(StaticDelegateShape), "IAdminAuditReader.GetAsync")]
    [InlineData(typeof(AuditLogWriteShape), "IAdminAuditLog.WriteAsync (an audit write)")]
    [InlineData(typeof(AuditLogAroundShape), "IAdminAuditLog.WriteAroundAsync (an audit write)")]
    [InlineData(typeof(UnitOfWorkCallbackShape), "IAdminAuditLog.WriteAsync (an audit write)")]
    [InlineData(typeof(ActivatorShape), "Activator.CreateInstance")]
    [InlineData(typeof(ActivatorShape), "IAdminEntityService.SearchAsync")]
    [InlineData(typeof(ConcurrencyTokenShape), "ConcurrencyTokenTypes (a direct entity read)")]
    [InlineData(typeof(MappedPropertiesShape), "MappedProperties (a direct entity read)")]
    [InlineData(typeof(ExpressionWalkShape), "get_Member (reflection: a member lookup)")]
    [InlineData(typeof(ActionRunnerShape), "AdminActionRunner.RunAsync (an action run outside AdminMcpWrites)")]
    public void The_scanner_finds_each_IL_shape(Type fixture, string expected)
    {
        var violations = BoundaryScanner.Scan([fixture], typeof(PipelineBoundaryTests).Assembly);

        Assert.Contains(violations, v => v.Member.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void The_scan_covers_the_entity_read_tools_and_their_helper_types()
    {
        var registrations = RegisteredTools();
        var tools = Package.GetTypes().Where(t => t.Namespace == ToolsNamespace).Select(t => t.Name).ToList();

        Assert.Contains(typeof(AdminKit.Mcp.Tools.EntityReadTools), registrations.Select(r => BoundaryScanner.Outermost(r.Method!.DeclaringType!)));
        Assert.Contains(nameof(AdminKit.Mcp.Tools.EntityAccess), tools);
        Assert.Contains(nameof(AdminKit.Mcp.Tools.McpValues), tools);
        Assert.Equal(PipelineNamespace, typeof(McpEntityExposure).Namespace);
    }

    [Fact]
    public void A_tool_type_that_registers_its_tool_is_not_refused_for_the_delegate_method_of_Create()
    {
        Assert.DoesNotContain(BoundaryScanner.Scan([typeof(AllowedRegistrationShape)], Package, PipelineNamespace, TokensNamespace), v => v.Member.Contains("get_Method", StringComparison.Ordinal));
    }

    [Fact]
    public void The_scanner_allows_the_scope_guard_and_the_helpers()
    {
        Assert.Empty(BoundaryScanner.Scan([typeof(AllowedShape)]));
    }

    [Fact]
    public void The_scanner_finds_the_reads_of_the_pipeline_helpers_so_a_broken_scanner_cannot_pass()
    {
        var rows = BoundaryScanner.Scan([typeof(AdminMcpRows)]).Select(v => v.Member).ToList();
        var audit = BoundaryScanner.Scan([typeof(AdminMcpAuditReads)]).Select(v => v.Member).ToList();

        Assert.Contains(rows, m => m.StartsWith("IAdminEntityService.SearchAsync", StringComparison.Ordinal));
        Assert.Contains(rows, m => m.StartsWith("IAdminEntityService.FindAsync", StringComparison.Ordinal));
        Assert.Contains(audit, m => m.StartsWith("IAdminAuditReader.ListAsync", StringComparison.Ordinal));
        Assert.Contains(audit, m => m.StartsWith("IAdminAuditReader.GetAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void The_entity_service_has_no_method_beyond_the_known_reads_and_the_allow_list()
    {
        // A new read method fails closed in the scan (it is not in the allow-list); this test names it for the review.
        string[] reads = ["SearchAsync", "FindAsync", "PrepareExportAsync", "ExportAsync", "SearchReferenceAsync", "ChoicesAsync"];
        var names = typeof(IAdminEntityService).GetMethods().Select(m => m.Name).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(reads.Concat(BoundaryScanner.AllowedServiceMethods).Concat(BoundaryScanner.ServiceWriteMethods).Order(StringComparer.Ordinal), names);
        Assert.NotNull(BoundaryScanner.Denied(typeof(IAdminEntityService).GetMethod("PrepareExportAsync")!));
    }

    [Fact]
    public void No_non_private_member_of_a_pipeline_type_hands_out_a_data_path_or_a_delegate_over_one()
    {
        var bad = new List<string>();
        foreach (var type in Package.GetTypes().Where(t => t.Namespace == PipelineNamespace && !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false)))
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var member in type.GetMembers(flags))
            {
                IEnumerable<Type> types = member switch
                {
                    FieldInfo { IsPrivate: false } f => [f.FieldType],
                    PropertyInfo p when p.GetMethod is { IsPrivate: false } || p.SetMethod is { IsPrivate: false } => [p.PropertyType],
                    MethodInfo { IsPrivate: false } m => [m.ReturnType, .. m.GetParameters().Select(x => x.ParameterType)],
                    ConstructorInfo => [],
                    _ => [],
                };
                if (types.Any(t => BoundaryScanner.Mentions(t, BoundaryScanner.IsDataPath)))
                {
                    bad.Add($"{type.Name}.{member.Name}");
                }
            }
        }

        Assert.True(bad.Count == 0, string.Join(", ", bad));
    }

    [Fact]
    public void The_data_path_rule_sees_a_delegate_over_a_service()
    {
        Assert.True(BoundaryScanner.Mentions(typeof(Func<IAdminEntityService, Task>), BoundaryScanner.IsDataPath));
        Assert.True(BoundaryScanner.Mentions(typeof(Func<Task<IQueryable<int>>>), BoundaryScanner.IsDataPath));
        Assert.True(BoundaryScanner.Mentions(typeof(Data.AdminKitDbContext), BoundaryScanner.IsDataPath));
        Assert.True(BoundaryScanner.Mentions(typeof(AdminAuditReader[]), BoundaryScanner.IsDataPath));
        Assert.False(BoundaryScanner.Mentions(typeof(Func<AdminEntityPage>), BoundaryScanner.IsDataPath));
        Assert.True(BoundaryScanner.IsEf(typeof(DbSet<Product>)));
    }

    /// <summary>The tools that <c>AddMcp</c> registers: the registrations of the packages and the tools of every source.</summary>
    internal static List<AdminMcpToolRegistration> RegisteredTools()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddFeatureFlags(new Microsoft.Extensions.Configuration.ConfigurationBuilder(), f => f.AddFlag("Checkout:NewFlow")).AddMcp();
        using var provider = services.BuildServiceProvider();
        return [.. provider.GetRequiredService<AdminMcpTools>().Registrations];
    }
}
