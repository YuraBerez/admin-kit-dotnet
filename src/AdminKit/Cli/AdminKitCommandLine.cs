using System.Globalization;

namespace AdminKit.Cli;

/// <summary>A parsed <c>admin-kit</c> command.</summary>
internal abstract record AdminKitCommand;

/// <summary><c>admin-kit migrate [--grant-to &lt;role&gt;]</c>.</summary>
internal sealed record MigrateCommand(string? GrantTo) : AdminKitCommand;

/// <summary><c>admin-kit create-superadmin --email &lt;e&gt; [--display-name &lt;n&gt;]</c>.</summary>
internal sealed record CreateSuperAdminCommand(string Email, string? DisplayName) : AdminKitCommand;

/// <summary><c>admin-kit setup-token [--expires 30m]</c>.</summary>
internal sealed record SetupTokenCommand(TimeSpan Expires) : AdminKitCommand;

/// <summary><c>admin-kit unlock --email &lt;e&gt;</c>.</summary>
internal sealed record UnlockCommand(string Email) : AdminKitCommand;

/// <summary><c>admin-kit reset-mfa --email &lt;e&gt;</c>.</summary>
internal sealed record ResetMfaCommand(string Email) : AdminKitCommand;

/// <summary><c>admin-kit reset-password --email &lt;e&gt;</c>.</summary>
internal sealed record ResetPasswordCommand(string Email) : AdminKitCommand;

/// <summary>The result of <see cref="AdminKitCommandLine.Parse"/>: a command or an error.</summary>
internal sealed record ParseResult(AdminKitCommand? Command, string? Error);

/// <summary>Parses the arguments after <c>admin-kit</c>.</summary>
internal static class AdminKitCommandLine
{
    public const string Prefix = "admin-kit";

    public static readonly TimeSpan DefaultSetupTokenLifetime = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MinSetupTokenLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxSetupTokenLifetime = TimeSpan.FromHours(24);

    public const string Usage = """
        Usage: <host> admin-kit <command> [options]

        Commands:
          migrate [--grant-to <role>]  Apply the AdminKit migrations to schema admin.
                                       --grant-to gives <role> SELECT, INSERT, UPDATE and DELETE
                                       on the AdminKit tables (the runtime role).
          create-superadmin --email <email> [--display-name <name>]
                                       Create an admin with the SuperAdmin role. The password comes
                                       from ADMINKIT_SUPERADMIN_PASSWORD or from standard input.
          setup-token [--expires 30m]  Create a one-time token for the /setup page (5m to 24h).
                                       Only when no active SuperAdmin exists.
          unlock --email <email>       Clear the lockout of an admin.
          reset-mfa --email <email>    Remove the TOTP authenticator and the recovery codes of an
                                       admin; the next sign-in enrolls again.
          reset-password --email <email>
                                       Set a new password. It comes from ADMINKIT_RESET_PASSWORD
                                       or from standard input. Also clears the lockout.

        A password is never accepted as an argument: arguments are visible in the process list and
        in the shell history.

        Exit codes: 0 success, 1 failure, 2 unknown command or bad arguments.
        """;

    /// <summary>True when the host's arguments are an AdminKit command.</summary>
    public static bool IsAdminKitCommand(string[] args) => args.Length > 0 && args[0] == Prefix;

    /// <summary>Parses <paramref name="args"/>, the arguments after <c>admin-kit</c>.</summary>
    public static ParseResult Parse(ReadOnlySpan<string> args)
    {
        if (args.IsEmpty)
        {
            return new ParseResult(null, "No command given.");
        }

        var command = args[0];
        foreach (var arg in args[1..])
        {
            if (arg.StartsWith("--password", StringComparison.OrdinalIgnoreCase))
            {
                return new ParseResult(null, "A password is never accepted as an argument. Use the environment variable or standard input.");
            }
        }

        return command switch
        {
            "migrate" => ParseMigrate(args[1..]),
            "create-superadmin" => WithOptions(args[1..], command, ["--email", "--display-name"], o =>
                Email(o, command) ?? new ParseResult(new CreateSuperAdminCommand(o["--email"], o.GetValueOrDefault("--display-name")), null)),
            "setup-token" => WithOptions(args[1..], command, ["--expires"], ParseSetupToken),
            "unlock" => WithOptions(args[1..], command, ["--email"], o => Email(o, command) ?? new ParseResult(new UnlockCommand(o["--email"]), null)),
            "reset-mfa" => WithOptions(args[1..], command, ["--email"], o => Email(o, command) ?? new ParseResult(new ResetMfaCommand(o["--email"]), null)),
            "reset-password" => WithOptions(args[1..], command, ["--email"], o => Email(o, command) ?? new ParseResult(new ResetPasswordCommand(o["--email"]), null)),
            _ => new ParseResult(null, $"Unknown command '{command}'."),
        };
    }

    /// <summary>Parses a lifetime such as <c>30m</c> or <c>2h</c>; null when the text is not one.</summary>
    public static TimeSpan? ParseLifetime(string value)
    {
        if (value.Length < 2 || !int.TryParse(value.AsSpan(0, value.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        return value[^1] switch
        {
            'm' => TimeSpan.FromMinutes(amount),
            'h' => TimeSpan.FromHours(amount),
            _ => null,
        };
    }

    private static ParseResult ParseSetupToken(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--expires", out var text))
        {
            return new ParseResult(new SetupTokenCommand(DefaultSetupTokenLifetime), null);
        }

        if (ParseLifetime(text) is not { } lifetime)
        {
            return new ParseResult(null, $"--expires '{text}' is not a lifetime. Use minutes or hours, for example 30m or 2h.");
        }

        return lifetime < MinSetupTokenLifetime || lifetime > MaxSetupTokenLifetime
            ? new ParseResult(null, "--expires must be from 5m to 24h.")
            : new ParseResult(new SetupTokenCommand(lifetime), null);
    }

    private static ParseResult? Email(Dictionary<string, string> options, string command) =>
        options.ContainsKey("--email") ? null : new ParseResult(null, $"'{command}' needs --email <email>.");

    private static ParseResult WithOptions(ReadOnlySpan<string> args, string command, string[] allowed, Func<Dictionary<string, string>, ParseResult> build)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            if (!allowed.Contains(name))
            {
                return new ParseResult(null, $"Unknown argument '{name}' for '{command}'.");
            }

            if (options.ContainsKey(name))
            {
                return new ParseResult(null, $"{name} is given more than once.");
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return new ParseResult(null, $"{name} needs a value.");
            }

            options[name] = args[++i];
        }

        return build(options);
    }

    private static ParseResult ParseMigrate(ReadOnlySpan<string> args)
    {
        string? grantTo = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != "--grant-to")
            {
                return new ParseResult(null, $"Unknown argument '{args[i]}' for 'migrate'.");
            }

            if (grantTo is not null)
            {
                return new ParseResult(null, "--grant-to is given more than once.");
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return new ParseResult(null, "--grant-to needs a role name.");
            }

            grantTo = args[++i];
        }

        return new ParseResult(new MigrateCommand(grantTo), null);
    }
}
