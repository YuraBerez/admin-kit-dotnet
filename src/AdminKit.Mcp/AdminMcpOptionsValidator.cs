using AdminKit.Entities;
using AdminKit.Mcp.Pipeline;
using AdminKit.Modules;
using Microsoft.Extensions.Options;

namespace AdminKit.Mcp;

/// <summary>
/// The start checks of <see cref="AdminMcpOptions"/> that need the registered entities and modules. Its
/// errors join the start validation of <see cref="AdminKitOptions"/>, so the host sees every problem in
/// one exception.
/// </summary>
internal sealed class AdminMcpOptionsValidator(AdminMcpOptions mcp, AdminEntityCatalog entities, AdminModuleCatalog modules, IServiceProvider services) : IValidateOptions<AdminKitOptions>
{
    /// <summary>The module ID of the feature flags package.</summary>
    internal const string FlagsModuleId = "flags";

    /// <summary>The CLR types of a concurrency token that the version text can encode (ADR-0024, D7).</summary>
    internal static readonly IReadOnlySet<Type> TokenTypes = new HashSet<Type>
    {
        typeof(uint), typeof(byte[]), typeof(int), typeof(long), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset),
    };

    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        var errors = Errors();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal List<string> Errors()
    {
        var errors = new List<string>();
        foreach (var key in mcp.Excluded.Where(k => entities.Find(k) is null))
        {
            errors.Add($"AddMcp: ExcludeEntity(\"{key}\") names an entity that is not registered. Register it with AddEntity or remove the call.");
        }

        foreach (var (key, opts) in mcp.Entities)
        {
            var where = $"AddMcp: Entity(\"{key}\")";
            if (entities.Find(key) is not { } entity)
            {
                errors.Add($"{where} names an entity that is not registered. Register it with AddEntity or remove the call.");
                continue;
            }

            if (mcp.Excluded.Contains(key))
            {
                errors.Add($"{where} has opt-ins, but ExcludeEntity(\"{key}\") removes it from MCP. Remove one of the two calls.");
            }

            if (opts.CanCreate && !entity.Has(AdminEntityOperations.Create))
            {
                errors.Add($"{where}: AllowCreate() needs AdminEntityOperations.Create on the entity.");
            }

            if (opts.CanUpdate && !entity.Has(AdminEntityOperations.Update))
            {
                errors.Add($"{where}: AllowUpdate() needs AdminEntityOperations.Update on the entity.");
            }

            if (opts.CanReveal && !opts.CanUpdate)
            {
                errors.Add($"{where}: RevealSensitive() needs AllowUpdate(). Only an admin who can change a row can read its sensitive values over MCP.");
            }

            if (opts.CanUpdate && entity.Has(AdminEntityOperations.Update))
            {
                CheckTokens(entity, where, errors);
            }

            var known = ActionIds(entity);
            foreach (var id in opts.Actions.Where(id => !known.Contains(id)))
            {
                errors.Add($"{where}: AllowActions names the action '{id}', which the entity does not have. The entity has: {(known.Count == 0 ? "no actions" : string.Join(", ", known.Order(StringComparer.Ordinal)))}.");
            }
        }

        // The exposure of the read tools is built at start, so a fault in it fails the start, not a call.
        if (errors.Count == 0)
        {
            try
            {
                // The write opt-ins are checked against the EF model at start (ADR-0024, amendment "entity write tools").
                if (services.GetService(typeof(McpEntityExposure)) is McpEntityExposure exposure)
                {
                    errors.AddRange(exposure.StartErrors);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
            {
                errors.Add($"AddMcp: the MCP view of the entities cannot be built: {ex.Message}");
            }
        }

        if (mcp.FeatureFlags.AllowWrites && !modules.Modules.Any(m => string.Equals(m.Id, FlagsModuleId, StringComparison.Ordinal)))
        {
            errors.Add("AddMcp: FeatureFlags.AllowWrites is true, but the feature flags module is not added. Call AddFeatureFlags or remove the setting.");
        }

        return errors;
    }

    /// <summary>True for a supported token type, also as <see cref="Nullable{T}"/>.</summary>
    internal static bool IsSupportedToken(Type type) => TokenTypes.Contains(Nullable.GetUnderlyingType(type) ?? type);

    private void CheckTokens(AdminEntity entity, string where, List<string> errors)
    {
        // Null: the context or the entity type is missing; the entity checks of AdminKit report it.
        if (entity.ConcurrencyTokenTypes(services) is not { } tokens)
        {
            return;
        }

        if (tokens.Count == 0)
        {
            errors.Add($"{where}: AllowUpdate() needs an EF concurrency token on the entity (for example IsRowVersion(), or xmin on PostgreSQL). Without a token, an update over MCP cannot detect a change by someone else.");
            return;
        }

        foreach (var type in tokens.Where(t => !IsSupportedToken(t)))
        {
            errors.Add($"{where}: AllowUpdate() does not support the concurrency token type {type.FullName}. Supported: uint, byte[], int, long, Guid, DateTime, DateTimeOffset.");
        }
    }

    private HashSet<string> ActionIds(AdminEntity entity)
    {
        var ids = AdminEntityActions.For(entity).Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        ids.UnionWith(modules.Actions.Where(a => a.FitsEntity(entity.Key)).Select(a => a.Action.Id));
        return ids;
    }
}
