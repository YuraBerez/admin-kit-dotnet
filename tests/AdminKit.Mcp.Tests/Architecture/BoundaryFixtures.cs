using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using AdminKit.Audit;
using AdminKit.Entities;
using Microsoft.EntityFrameworkCore;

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

/// <summary>What a tool may do: the writes and the scope guard of the service, the pipeline helpers.</summary>
internal static class AllowedShape
{
    public static async Task<bool> RunAsync(IAdminEntityService service, AdminEntity entity, AdminKit.Mcp.Pipeline.IAdminMcpCall call)
    {
        var created = await service.CreateAsync(entity, new Dictionary<string, object?>(), null).ConfigureAwait(false);
        var page = await call.Rows.SearchAsync(entity, new AdminEntityQuery { PageSize = 5 }, CancellationToken.None).ConfigureAwait(false);
        return created.Succeeded && page.Rows.Count > 0 && await service.InScopeAsync(entity, "1").ConfigureAwait(false) && entity.Permission("read").Length > 0;
    }
}
