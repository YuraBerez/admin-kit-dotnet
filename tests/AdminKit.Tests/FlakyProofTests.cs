namespace AdminKit.Tests;

// Temporary proof of the flaky-test policy. Fails on the first run, passes on the re-run.
public class FlakyProofTests
{
    [Fact]
    public void Fails_once_then_passes()
    {
        var run = Environment.GetEnvironmentVariable("GITHUB_RUN_ID") ?? "local";
        var attempt = Environment.GetEnvironmentVariable("GITHUB_RUN_ATTEMPT") ?? "0";
        var marker = Path.Combine(Path.GetTempPath(), $"flaky-proof-{run}-{attempt}-main");
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker, "first run");
            Assert.Fail("Deliberate failure on the first run.");
        }
    }
}
