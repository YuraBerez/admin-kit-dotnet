using System.Text;

namespace AdminKit.Cli;

/// <summary>The input of a command: environment variables and standard input.</summary>
internal sealed class CliInput(
    Func<string, string?> getEnvironmentVariable,
    TextReader standardInput,
    bool isInputRedirected,
    Func<ConsoleKeyInfo> readKey)
{
    /// <summary>The process environment and console.</summary>
    public static CliInput FromConsole() => new(
        Environment.GetEnvironmentVariable,
        Console.In,
        Console.IsInputRedirected,
        () => Console.ReadKey(intercept: true));

    /// <summary>
    /// Reads a new password: from <paramref name="variable"/> when it is set; else from standard
    /// input: one line when the input is redirected, or twice without echo from a terminal (the
    /// prompts go to <paramref name="prompt"/>).
    /// </summary>
    public (string? Password, string? Error) ReadNewPassword(string variable, TextWriter prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (getEnvironmentVariable(variable) is { } fromEnvironment)
        {
            return (fromEnvironment, null);
        }

        if (isInputRedirected)
        {
            return standardInput.ReadLine() is { } line
                ? (line, null)
                : (null, $"No password: set {variable} or write it to standard input.");
        }

        prompt.Write("Password: ");
        var first = ReadHidden();
        prompt.WriteLine();
        prompt.Write("Password again: ");
        var second = ReadHidden();
        prompt.WriteLine();
        return string.Equals(first, second, StringComparison.Ordinal) ? (first, null) : (null, "The two passwords are not the same.");
    }

    private string ReadHidden()
    {
        var text = new StringBuilder();
        while (true)
        {
            var key = readKey();
            if (key.Key == ConsoleKey.Enter)
            {
                return text.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (text.Length > 0)
                {
                    text.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                text.Append(key.KeyChar);
            }
        }
    }
}
