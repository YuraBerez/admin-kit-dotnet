namespace AdminKit.Cli;

/// <summary>A parsed <c>admin-kit</c> command.</summary>
internal abstract record AdminKitCommand;

/// <summary><c>admin-kit migrate [--grant-to &lt;role&gt;]</c>.</summary>
internal sealed record MigrateCommand(string? GrantTo) : AdminKitCommand;

/// <summary>The result of <see cref="AdminKitCommandLine.Parse"/>: a command or an error.</summary>
internal sealed record ParseResult(AdminKitCommand? Command, string? Error);

/// <summary>Parses the arguments after <c>admin-kit</c>.</summary>
internal static class AdminKitCommandLine
{
    public const string Prefix = "admin-kit";

    public const string Usage = """
        Usage: <host> admin-kit <command> [options]

        Commands:
          migrate [--grant-to <role>]  Apply the AdminKit migrations to schema admin.
                                       --grant-to gives <role> SELECT, INSERT, UPDATE and DELETE
                                       on the AdminKit tables (the runtime role).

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

        return args[0] switch
        {
            "migrate" => ParseMigrate(args[1..]),
            _ => new ParseResult(null, $"Unknown command '{args[0]}'."),
        };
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
