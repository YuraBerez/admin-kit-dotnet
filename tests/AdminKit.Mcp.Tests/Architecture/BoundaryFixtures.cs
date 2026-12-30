using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using AdminKit.Audit;
using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests.Architecture.Fixtures;

// Positive fixtures of the boundary scanner: each type reads rows or the audit log in one IL shape that a tool
// must not use. The scanner must find each one. None of these methods runs.

internal static class AsyncShape
{
    public static async Task<int> RunAsync(IAdminEntityService service, AdminEntity entity)
    {
        var page = await service.SearchAsync(entity, new AdminEntityQuery()).ConfigureAwait(false);
        return page.Rows.Count;
    }
}

internal static class ClosureShape
{
    public static Func<Task<AdminEntityPage>> Run(AdminEntity entity, IServiceProvider services)
    {
        var query = new AdminEntityQuery();
        return () => entity.QueryAsync(services, query, CancellationToken.None);
    }
}

internal static class StaticLambdaShape
{
    public static Func<IAdminEntityService, AdminEntity, Task<AdminEntityRecord?>> Run() =>
        static (service, entity) => service.FindAsync(entity, "1");
}

internal static class LocalFunctionShape
{
    public static Task<AdminAuditDetail?> Run(IAdminAuditReader reader)
    {
        return Read(1);

        Task<AdminAuditDetail?> Read(long id) => reader.GetAsync(id);
    }
}

internal static class MethodGroupShape
{
    public static Func<AdminEntity, AdminEntityQuery, CancellationToken, Task<AdminEntityPage>> Virtual(IAdminEntityService service) => service.SearchAsync;

    public static Func<IQueryable<Product>, IQueryable<Product>> Static() => EntityFrameworkQueryableExtensions.AsNoTracking;
}

internal sealed class GenericShape<T>
    where T : class
{
    public static IQueryable<TItem> Run<TItem>(IQueryable<TItem> rows)
        where TItem : class => rows.AsNoTracking();

    public static Type Item() => typeof(T);
}

internal static class ExpressionShape
{
    public static Expression<Func<IAdminEntityService, AdminEntity, Task<AdminEntityPage>>> Run() =>
        (service, entity) => service.SearchAsync(entity, new AdminEntityQuery(), CancellationToken.None);
}

internal static class ReflectionShape
{
    public static object? Run(IAdminEntityService service) =>
        typeof(IAdminEntityService).GetMethod(nameof(IAdminEntityService.SearchAsync))!.Invoke(service, null);
}

internal static class DynamicShape
{
    public static object Run(object service)
    {
        dynamic target = service;
        return target.SearchAsync(null, null);
    }
}

internal static class UnsafeAccessorShape
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "QueryAsync")]
    public static extern Task<AdminEntityPage> Query(AdminEntity entity, IServiceProvider services, AdminEntityQuery query, CancellationToken cancellationToken);
}

internal static class AuditAfterShape
{
    public static object? Run(AdminEntityWriteResult result) => result.AuditAfter;
}

internal static class ContextShape
{
    public static int Run(Data.AdminKitDbContext context) => context.AuditEntries.Count();
}

internal static class DirectWriteShape
{
    public static Task<AdminEntityWriteResult> Run(AdminEntity entity, IServiceProvider services) =>
        entity.CreateAsync(services, new AdminEntityWrite(null, new Dictionary<string, object?>(), null, null), CancellationToken.None);
}

internal static class ConcreteServiceShape
{
    public static Task<AdminEntityRecord?> Run(AdminEntityService service, AdminEntity entity) => service.FindAsync(entity, "1");
}

internal static class FollowedShape
{
    // Calls into a helper of the scanned assembly that the scan follows.
    public static Task<int> Run(IAdminEntityService service, AdminEntity entity) => Helper.CountAsync(service, entity);

    private static class Helper
    {
        public static async Task<int> CountAsync(IAdminEntityService service, AdminEntity entity) =>
            (await service.SearchAsync(entity, new AdminEntityQuery()).ConfigureAwait(false)).Rows.Count;
    }
}

internal static class ExpressionByNameShape
{
    // Expression.Call by method name, then Compile: no reflection API in the IL.
    public static Func<IAdminEntityService, Task<AdminEntityPage>> Run(AdminEntity entity)
    {
        var service = Expression.Parameter(typeof(IAdminEntityService));
        var call = Expression.Call(service, "SearchAsync", null, Expression.Constant(entity), Expression.Constant(new AdminEntityQuery()), Expression.Constant(CancellationToken.None));
        return Expression.Lambda<Func<IAdminEntityService, Task<AdminEntityPage>>>(call, service).Compile();
    }
}

internal static class RuntimeMethodShape
{
    public static Delegate Run(AdminEntity entity)
    {
        var method = typeof(IAdminEntityService).GetRuntimeMethod("SearchAsync", [typeof(AdminEntity), typeof(AdminEntityQuery), typeof(CancellationToken)])!;
        var service = Expression.Parameter(typeof(IAdminEntityService));
        var call = Expression.Call(service, method, Expression.Constant(entity), Expression.Constant(new AdminEntityQuery()), Expression.Constant(CancellationToken.None));
        return Expression.Lambda(call, service).Compile();
    }
}

internal static class GetMemberShape
{
    public static MethodInfo Run() => (MethodInfo)typeof(IAdminEntityService).GetMember("SearchAsync")[0];
}

internal static class PropertyValueShape
{
    public static object? Run(AdminEntityWriteResult result) => typeof(AdminEntityWriteResult).GetProperty("AuditAfter")!.GetValue(result);
}

/// <summary>A tool made from a lambda: its method is in the nested compiler type <c>+&lt;&gt;c</c>.</summary>
internal static class LambdaToolShape
{
    public static AdminMcpToolRegistration Create() => AdminMcpToolRegistration.Create(
        async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
        {
            var services = r.Services!;
            var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
            var page = await services.GetRequiredService<IAdminEntityService>().SearchAsync(entity, new AdminEntityQuery(), ct).ConfigureAwait(false);
            return AdminMcpResult.Ok(page.Rows.Count);
        },
        "zz_lambda",
        "A probe.",
        AdminMcpToolKind.Read);
}

/// <summary>A write registered as a read tool by mistake, through the pipeline write helper and through the service.</summary>
internal static class MisregisteredWriteShape
{
    public static AdminMcpToolRegistration ThroughHelper() => AdminMcpToolRegistration.Create(
        async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
        {
            var services = r.Services!;
            var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
            var result = await services.GetRequiredService<IAdminMcpCall>().Writes
                .UpdateAsync(entity, "1", new Dictionary<string, object?> { ["name"] = "x" }, null, null, ct).ConfigureAwait(false);
            return AdminMcpResult.Ok(result.Succeeded);
        },
        "zz_write_as_read",
        "A probe.",
        AdminMcpToolKind.Read);

    public static AdminMcpToolRegistration ThroughService() => AdminMcpToolRegistration.Create(
        (RequestContext<CallToolRequestParams> r, CancellationToken ct) => RunAsync(r.Services!, ct),
        "zz_service_write_as_read",
        "A probe.",
        AdminMcpToolKind.Read);

    public static AdminMcpToolRegistration AsWrite() => AdminMcpToolRegistration.Create(
        async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
        {
            var services = r.Services!;
            var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
            var result = await services.GetRequiredService<IAdminMcpCall>().Writes
                .CreateAsync(entity, new Dictionary<string, object?> { ["name"] = "x" }, null, ct).ConfigureAwait(false);
            return AdminMcpResult.Ok(result.Succeeded);
        },
        "zz_write",
        "A probe.",
        AdminMcpToolKind.Write,
        (_, _) => ValueTask.FromResult(true));

    // Reached from the lambda: the scan follows the call.
    private static async Task<AdminMcpResult<bool>> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
        var result = await services.GetRequiredService<IAdminEntityService>().DeleteAsync(entity, "1", "probe", ct).ConfigureAwait(false);
        return AdminMcpResult.Ok(result.Succeeded);
    }
}

internal static class DirectServiceWriteShape
{
    public static Task<AdminEntityWriteResult> Run(IAdminEntityService service, AdminEntity entity) => service.UpdateAsync(entity, "1", new Dictionary<string, object?>(), null, null);
}

/// <summary>A row source behind an interface: the call in the IL names only the interface method.</summary>
internal interface IZzRowSource
{
    Task<AdminEntityPage> ReadAsync(AdminEntity entity);
}

internal sealed class ZzRowSource(IAdminEntityService service) : IZzRowSource
{
    public Task<AdminEntityPage> ReadAsync(AdminEntity entity) => service.SearchAsync(entity, new AdminEntityQuery());
}

internal static class InterfaceDispatchShape
{
    public static Task<AdminEntityPage> Run(IServiceProvider services, AdminEntity entity) => services.GetRequiredService<IZzRowSource>().ReadAsync(entity);
}

/// <summary>The same through an abstract base and an override.</summary>
internal abstract class ZzReaderBase
{
    public abstract Task<AdminEntityRecord?> ReadAsync(IAdminEntityService service, AdminEntity entity);
}

internal sealed class ZzReader : ZzReaderBase
{
    public override Task<AdminEntityRecord?> ReadAsync(IAdminEntityService service, AdminEntity entity) => service.FindAsync(entity, "1");
}

internal static class VirtualDispatchShape
{
    public static Task<AdminEntityRecord?> Run(ZzReaderBase reader, IAdminEntityService service, AdminEntity entity) => reader.ReadAsync(service, entity);
}

/// <summary>A static delegate field that the static constructor sets: the call in the IL is ldsfld and Invoke.</summary>
internal static class ZzDelegates
{
    public static readonly Func<IServiceProvider, AdminEntity, Task<AdminEntityPage>> Fn =
        (services, entity) => services.GetRequiredService<IAdminAuditReaderProbe>().ReadAsync(entity);
}

/// <summary>Reached only through <see cref="ZzDelegates"/>.</summary>
internal interface IAdminAuditReaderProbe
{
    Task<AdminEntityPage> ReadAsync(AdminEntity entity);
}

internal sealed class ZzAuditProbe(IAdminAuditReader reader) : IAdminAuditReaderProbe
{
    public async Task<AdminEntityPage> ReadAsync(AdminEntity entity)
    {
        await reader.GetAsync(1).ConfigureAwait(false);
        return new AdminEntityPage([], 0, false);
    }
}

internal static class StaticDelegateShape
{
    public static Task<AdminEntityPage> Run(IServiceProvider services, AdminEntity entity) => ZzDelegates.Fn(services, entity);
}

/// <summary>Types that only Activator makes: the constructor reads.</summary>
internal sealed class ZzActivated
{
    public ZzActivated(IAdminEntityService service, AdminEntity entity) => Pending = service.SearchAsync(entity, new AdminEntityQuery());

    public Task<AdminEntityPage> Pending { get; }
}

internal sealed class ZzActivated2
{
    public ZzActivated2() => Pending = ZzActivatedRead.Run();

    public Task<int> Pending { get; }
}

internal static class ZzActivatedRead
{
    public static Task<int> Run() => Task.FromResult(typeof(Data.AdminKitDbContext).Name.Length);

    public static int Count(Data.AdminKitDbContext context) => context.AuditEntries.Count();
}

internal static class ActivatorShape
{
    public static object? Run(IAdminEntityService service, AdminEntity entity) => Activator.CreateInstance(typeof(ZzActivated), service, entity);

    public static ZzActivated2 Generic() => Activator.CreateInstance<ZzActivated2>();
}

/// <summary>What a tool may do: the pipeline helpers and the scope guard of the service.</summary>
internal static class AllowedShape
{
    public static async Task<bool> RunAsync(IAdminEntityService service, AdminEntity entity, IAdminMcpCall call)
    {
        var created = await call.Writes.CreateAsync(entity, new Dictionary<string, object?>(), null, CancellationToken.None).ConfigureAwait(false);
        var page = await call.Rows.SearchAsync(entity, new AdminEntityQuery { PageSize = 5 }, CancellationToken.None).ConfigureAwait(false);
        return created.Succeeded && page.Rows.Count > 0 && await service.InScopeAsync(entity, "1").ConfigureAwait(false) && entity.Permission("read").Length > 0;
    }
}

/// <summary>A tool type that registers its own tool (it calls AdminMcpToolRegistration.Create).</summary>
internal static class AllowedRegistrationShape
{
    public static AdminMcpToolRegistration Create() => AdminMcpToolRegistration.Create(() => AdminMcpResult.Ok(1), "zz_ok", "A probe.", AdminMcpToolKind.Read);
}

/// <summary>A tool that reads the EF model through the entity: the service provider parameter is a data path.</summary>
internal static class ConcurrencyTokenShape
{
    public static int Run(AdminEntity entity, IServiceProvider services) => entity.ConcurrencyTokenTypes(services)?.Count ?? 0;
}

/// <summary>The member walk of the exposure in a tool type: it reads members of an expression tree.</summary>
internal static class ExpressionWalkShape
{
    public static string Run(AdminEntityMember member) =>
        member.Getter.Body is MemberExpression access ? access.Member.Name : string.Empty;
}

/// <summary>A tool that reads the mapped properties of the EF model.</summary>
internal static class MappedPropertiesShape
{
    public static int Run(AdminEntity entity, IServiceProvider services) => entity.MappedProperties(services)?.Count ?? 0;
}

/// <summary>Tool types that use the audit reader, the audit writer, the audit log service or the context directly.</summary>
internal static class AuditReaderToolShape
{
    public static Task<AdminAuditPage> Run(IAdminAuditReader reader) => reader.ListAsync(new AdminAuditPageRequest(new AdminAuditFilter(), 5));
}

internal static class AuditWriterToolShape
{
    public static Task<long> Run(AdminAuditWriter writer, AdminActor actor, AdminAuditEntry entry) => writer.WriteAsync(actor, entry, null, "c", CancellationToken.None);
}

internal static class AuditLogWriteShape
{
    public static Task Run(IAdminAuditLog log, AdminAuditEntry entry) => log.WriteAsync(entry);
}

internal static class FactoryToolShape
{
    public static Task<Data.AdminKitDbContext> Run(Data.AdminDbContextFactory factory) => factory.CreateAsync();
}

internal static class AuditLogAroundShape
{
    public static Task<int> Run(IAdminAuditLog log, AdminAuditEntry entry) => log.WriteAroundAsync(entry, _ => Task.FromResult(1), CancellationToken.None);
}

internal static class UnitOfWorkCallbackShape
{
    // The work callback is a closure type of the handler: its body is scanned like the handler.
    public static Task<int> Run(IAdminUnitOfWork unitOfWork, IAdminAuditLog log, AdminAuditEntry entry) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            await log.WriteAsync(entry, ct);
            return 1;
        });
}

/// <summary>A tool that runs an action through the runner itself, not through <c>AdminMcpWrites</c>.</summary>
internal static class ActionRunnerShape
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var runner = services.GetRequiredService<AdminKit.Modules.AdminActionRunner>();
        var run = await runner.RunAsync("entities.products.delete", new AdminEntityRef("products", "1"), "probe", ct).ConfigureAwait(false);
        return (int)run.Status;
    }
}

/// <summary>Read tools that reach the previews of the writes and the scope guard of deleted rows.</summary>
internal static class PreviewAsReadShape
{
    public static AdminMcpToolRegistration ThroughHelper() => AdminMcpToolRegistration.Create(
        async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
        {
            var services = r.Services!;
            var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
            var result = await services.GetRequiredService<IAdminMcpCall>().Writes
                .PreviewCreateAsync(entity, new Dictionary<string, object?> { ["name"] = "x" }, null, ct).ConfigureAwait(false);
            return AdminMcpResult.Ok(result.Succeeded);
        },
        "zz_preview_as_read",
        "A probe.",
        AdminMcpToolKind.Read);

    public static AdminMcpToolRegistration ThroughService() => AdminMcpToolRegistration.Create(
        async (RequestContext<CallToolRequestParams> r, CancellationToken ct) =>
        {
            var services = r.Services!;
            var entity = services.GetRequiredService<AdminEntityCatalog>().Find("products")!;
            var service = services.GetRequiredService<IAdminEntityService>();
            var result = await service.PreviewUpdateAsync(entity, "1", new Dictionary<string, object?> { ["name"] = "x" }, null, null, ct).ConfigureAwait(false);
            return AdminMcpResult.Ok(result.Succeeded && await service.InScopeAsync(entity, "1", deleted: true, ct).ConfigureAwait(false));
        },
        "zz_service_preview_as_read",
        "A probe.",
        AdminMcpToolKind.Read);
}
