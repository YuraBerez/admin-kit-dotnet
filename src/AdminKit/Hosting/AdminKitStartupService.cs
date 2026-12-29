using AdminKit.Accounts;
using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Modules;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.Hosting;

/// <summary>
/// Start tasks of AdminKit. It runs in <see cref="StartingAsync"/>, so the migration completes
/// before the server accepts requests.
/// </summary>
internal sealed partial class AdminKitStartupService(
    IOptions<AdminKitOptions> options,
    AdminKitPath path,
    AdminKitMigrator migrator,
    AdminCodeRoleSync codeRoles,
    IAdminAuditStartCheck auditCheck,
    IEnumerable<AdminBranchEndpoint> branchEndpoints,
    IEnumerable<AdminSessionsSection> sessionsSections,
    IOptions<AuthenticationOptions> authentication,
    IOptions<AuthorizationOptions> authorization,
    IServiceProvider services,
    ILogger<AdminKitStartupService> logger) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        if (!path.IsMapped)
        {
            throw new InvalidOperationException(
                "AdminKit is registered but not mapped. Call app.MapAdminKit(...) after builder.Build() and before app.UseAuthorization().");
        }

        var value = options.Value;

        // The seams of the friend assemblies (ADR-0024). Without a registration nothing is checked.
        var seamErrors = AdminBranchEndpoint.Validate([.. branchEndpoints], authentication.Value, authorization.Value)
            .Concat(AdminSessionsSection.Validate(sessionsSections))
            .ToList();
        if (seamErrors.Count > 0)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(AdminKitOptions), seamErrors);
        }

        // V19: a module must not replace the services that make every admin check.
        var replaced = await AdminSecurityServicesCheck.CheckAsync(services).ConfigureAwait(false);
        if (replaced.Count > 0)
        {
            throw new OptionsValidationException(Options.DefaultName, typeof(AdminKitOptions), replaced);
        }

        if (value.Cache.UseDistributedCache && services.GetService(typeof(Microsoft.Extensions.Caching.Distributed.IDistributedCache)) is null)
        {
            throw new InvalidOperationException(
                "AdminKitOptions.Cache.UseDistributedCache is true, but the host has no IDistributedCache. Register one, for example services.AddStackExchangeRedisCache(...), or set UseDistributedCache to false.");
        }

        if (value.ApplyMigrationsOnStart)
        {
            if (value.MigrationsConnectionString is not null && value.MigrationsGrantTo is null)
            {
                LogNoGrant(logger);
            }

            await migrator.MigrateAsync(value.MigrationsGrantTo, cancellationToken).ConfigureAwait(false);
        }

        // Also without start migrations: a missing audit table or a runtime role that cannot
        // insert stops the start (fail closed).
        await auditCheck.CheckAsync(cancellationToken).ConfigureAwait(false);

        if (value.ApplyMigrationsOnStart)
        {
            // A failed sync stops the start, as a failed migration does.
            await codeRoles.SyncAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "AdminKit applies migrations with MigrationsConnectionString, but MigrationsGrantTo is not set. The runtime role can lack rights on new tables after an upgrade. Set o.MigrationsGrantTo to the runtime role.")]
    private static partial void LogNoGrant(ILogger logger);
}
