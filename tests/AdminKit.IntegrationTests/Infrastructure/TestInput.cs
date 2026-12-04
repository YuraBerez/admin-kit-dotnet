using AdminKit.Cli;

namespace AdminKit.IntegrationTests.Infrastructure;

/// <summary>Command input for tests: no real environment variables and no real console.</summary>
internal static class TestInput
{
    /// <summary>No variable, and standard input redirected and empty.</summary>
    public static CliInput None { get; } = Redirected(string.Empty);

    /// <summary>One environment variable.</summary>
    public static CliInput Environment(string name, string value) =>
        new(n => n == name ? value : null, TextReader.Null, isInputRedirected: true, () => throw new InvalidOperationException("No terminal."));

    /// <summary>Redirected standard input with <paramref name="text"/>.</summary>
    public static CliInput Redirected(string text) =>
        new(_ => null, new StringReader(text), isInputRedirected: true, () => throw new InvalidOperationException("No terminal."));
}
