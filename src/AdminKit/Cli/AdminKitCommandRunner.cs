using System.Data.Common;
using AdminKit.Authorization;
using AdminKit.Data;
using AdminKit.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminKit.Cli;

/// <summary>Runs an <c>admin-kit</c> command on the host's services and returns the exit code.</summary>
internal static class AdminKitCommandRunner
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int UsageError = 2;

    /// <summary>
    /// Returns null when <paramref name="args"/> is not an AdminKit command; otherwise runs it and
    /// returns the exit code.
    /// </summary>
    public static async Task<int?> RunAsync(
        IServiceProvider services,
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        CliInput? input = null)
    {
        if (!AdminKitCommandLine.IsAdminKitCommand(args))
        {
            return null;
        }

        var parsed = AdminKitCommandLine.Parse(args.AsSpan(1));
        if (parsed.Command is not { } command)
        {
            await error.WriteLineAsync($"admin-kit: {parsed.Error}").ConfigureAwait(false);
            await error.WriteLineAsync(AdminKitCommandLine.Usage).ConfigureAwait(false);
            return UsageError;
        }

        if (services.GetService<AdminKitMarker>() is null)
        {
            await error.WriteLineAsync("admin-kit: AdminKit is not registered. Call services.AddAdminKit(...) in the host.").ConfigureAwait(false);
            return Failure;
        }

        // A usage error comes before the options check, as for the other arguments. The dialect comes
        // from the configure delegates, without the validation.
        if (command is MigrateCommand { GrantTo: { } role } && ConfiguredDialect(services) is { } dialect && RoleError(dialect, role) is { } roleError)
        {
            await error.WriteLineAsync($"admin-kit migrate: --grant-to '{role}': {roleError}").ConfigureAwait(false);
            return UsageError;
        }

        try
        {
            // Hosted services do not start for a command, so ValidateOnStart does not run.
            _ = services.GetRequiredService<IOptions<AdminKitOptions>>().Value;
        }
        catch (OptionsValidationException ex)
        {
            await error.WriteLineAsync($"admin-kit: the AdminKit options are not valid. {ex.Message}").ConfigureAwait(false);
            return Failure;
        }

        try
        {
            var accounts = services.GetRequiredService<AdminAccountCommands>();
            input ??= CliInput.FromConsole();
            switch (command)
            {
                case CreateSuperAdminCommand create:
                    return await accounts.CreateSuperAdminAsync(create, input, output, error, cancellationToken).ConfigureAwait(false);
                case SetupTokenCommand setup:
                    return await accounts.CreateSetupTokenAsync(setup, output, error, cancellationToken).ConfigureAwait(false);
                case UnlockCommand unlock:
                    return await accounts.UnlockAsync(unlock, output, error, cancellationToken).ConfigureAwait(false);
                case ResetMfaCommand resetMfa:
                    return await accounts.ResetMfaAsync(resetMfa, output, error, cancellationToken).ConfigureAwait(false);
                case ResetPasswordCommand resetPassword:
                    return await accounts.ResetPasswordAsync(resetPassword, input, output, error, cancellationToken).ConfigureAwait(false);
                case MigrateCommand migrate:
                    await services.GetRequiredService<AdminKitMigrator>().MigrateAsync(migrate.GrantTo, cancellationToken).ConfigureAwait(false);
                    await output.WriteLineAsync("admin-kit migrate: the AdminKit migrations are applied.").ConfigureAwait(false);
                    if (migrate.GrantTo is not null)
                    {
                        await output.WriteLineAsync($"admin-kit migrate: role '{migrate.GrantTo}' has the runtime rights on schema admin.").ConfigureAwait(false);
                    }

                    var synced = await services.GetRequiredService<AdminCodeRoleSync>().SyncAsync(cancellationToken).ConfigureAwait(false);
                    await output.WriteLineAsync(synced.Skipped
                        ? "admin-kit migrate: the code roles were not synced: a process that started later already synced them."
                        : $"admin-kit migrate: the code roles are synced ({synced.Inserted} inserted, {synced.Updated} updated, {synced.Removed} removed from code).").ConfigureAwait(false);
                    foreach (var conflict in synced.Conflicts)
                    {
                        await error.WriteLineAsync($"admin-kit migrate: warning: the code role '{conflict}' is not applied, because a custom role has the same name.").ConfigureAwait(false);
                    }

                    break;
            }

            return Success;
        }
        catch (GrantRoleRejectedException ex)
        {
            await error.WriteLineAsync($"admin-kit migrate: --grant-to: {ex.Message}").ConfigureAwait(false);
            return UsageError;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException or InvalidOperationException or ArgumentException or TimeoutException)
        {
            await error.WriteLineAsync($"admin-kit: the command failed. {ex.Message}").ConfigureAwait(false);
            return Failure;
        }
    }

    private static AdminDbDialect? ConfiguredDialect(IServiceProvider services)
    {
        var options = new AdminKitOptions();
        foreach (var configure in services.GetServices<IConfigureOptions<AdminKitOptions>>())
        {
            configure.Configure(options);
        }

        return options.Dialect;
    }

    private static string? RoleError(AdminDbDialect dialect, string role) =>
        dialect.HasRoles ? dialect.ValidateRuntimeRole(role) : $"{dialect.Name} has no database roles; run migrate without --grant-to.";
}
