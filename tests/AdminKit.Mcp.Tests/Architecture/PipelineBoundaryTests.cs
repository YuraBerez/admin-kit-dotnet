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
        var tools = Package.GetTypes().Where(t => t.Namespace?.StartsWith(ToolsNamespace, StringComparison.Ordinal) == true)
            .Concat(RegisteredToolTypes())
            .Where(t => !t.IsNested)
            .Distinct()
            .ToList();

        var violations = BoundaryScanner.Scan(tools, Package, PipelineNamespace, TokensNamespace);

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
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
    [InlineData(typeof(DirectWriteShape), "CreateAsync (a direct entity read)")]
    [InlineData(typeof(ConcreteServiceShape), "AdminEntityService.FindAsync")]
    [InlineData(typeof(FollowedShape), "IAdminEntityService.SearchAsync")]
    public void The_scanner_finds_each_IL_shape(Type fixture, string expected)
    {
        var violations = BoundaryScanner.Scan([fixture], typeof(PipelineBoundaryTests).Assembly);

        Assert.Contains(violations, v => v.Member.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void The_scanner_allows_the_writes_the_scope_guard_and_the_helpers()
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
        string[] reads = ["SearchAsync", "FindAsync", "PrepareExportAsync", "ExportAsync", "SearchReferenceAsync"];
        var names = typeof(IAdminEntityService).GetMethods().Select(m => m.Name).Distinct().Order(StringComparer.Ordinal);

        Assert.Equal(reads.Concat(BoundaryScanner.AllowedServiceMethods).Order(StringComparer.Ordinal), names);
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

    /// <summary>The declaring types of the tools that <c>AddMcp</c> registers.</summary>
    private static IEnumerable<Type> RegisteredToolTypes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAdminKit(o =>
        {
            o.UseSqlite("Data Source=unused.db");
            o.TotpIssuer = "Example Admin";
            o.AllowUnpersistedDataProtectionKeys = true;
        }).AddMcp();
        using var provider = services.BuildServiceProvider();
        return [.. provider.GetServices<AdminMcpToolRegistration>().Select(r => r.DeclaringType).OfType<Type>()];
    }
}
