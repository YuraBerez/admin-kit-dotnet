using AdminKit.Cli;

namespace AdminKit.Tests.Cli;

public sealed class CliInputTests
{
    private const string Variable = "ADMINKIT_TEST_PASSWORD";

    [Fact]
    public void Environment_variable_wins_over_standard_input()
    {
        var input = new CliInput(n => n == Variable ? "from-env" : null, new StringReader("from-stdin\n"), true, NoTerminal);

        Assert.Equal(("from-env", (string?)null), input.ReadNewPassword(Variable, TextWriter.Null));
    }

    [Fact]
    public void Redirected_input_gives_one_line()
    {
        var input = new CliInput(_ => null, new StringReader("first line\nsecond line\n"), true, NoTerminal);

        Assert.Equal(("first line", (string?)null), input.ReadNewPassword(Variable, TextWriter.Null));
    }

    [Fact]
    public void Empty_redirected_input_is_an_error_that_names_the_variable()
    {
        var input = new CliInput(_ => null, new StringReader(string.Empty), true, NoTerminal);

        var (password, error) = input.ReadNewPassword(Variable, TextWriter.Null);

        Assert.Null(password);
        Assert.Contains(Variable, error, StringComparison.Ordinal);
    }

    [Fact]
    public void Terminal_reads_twice_without_echo_and_handles_backspace()
    {
        var keys = new Queue<ConsoleKeyInfo>(Keys("secrex\bt pass\n").Concat(Keys("secret pass\n")));
        var input = new CliInput(_ => null, TextReader.Null, false, keys.Dequeue);
        using var prompt = new StringWriter();

        var (password, error) = input.ReadNewPassword(Variable, prompt);

        Assert.Equal("secret pass", password);
        Assert.Null(error);
        Assert.Contains("Password again:", prompt.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", prompt.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Terminal_entries_that_differ_are_an_error()
    {
        var keys = new Queue<ConsoleKeyInfo>(Keys("one secret\n").Concat(Keys("two secret\n")));
        var input = new CliInput(_ => null, TextReader.Null, false, keys.Dequeue);

        var (password, error) = input.ReadNewPassword(Variable, TextWriter.Null);

        Assert.Null(password);
        Assert.Contains("not the same", error, StringComparison.Ordinal);
    }

    private static ConsoleKeyInfo NoTerminal() => throw new InvalidOperationException("No terminal.");

    private static IEnumerable<ConsoleKeyInfo> Keys(string text) => text.Select(c => c switch
    {
        '\n' => new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false),
        '\b' => new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
        _ => new ConsoleKeyInfo(c, ConsoleKey.A, false, false, false),
    });
}
