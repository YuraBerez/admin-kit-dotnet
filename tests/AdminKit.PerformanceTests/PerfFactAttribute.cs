namespace AdminKit.PerformanceTests;

/// <summary>A fact that runs only when <c>ADMINKIT_PERF=1</c> is set. CI and release run the whole solution, so the heavy seed must be opt-in at the test level.</summary>
public sealed class PerfFactAttribute : FactAttribute
{
    public const string Variable = "ADMINKIT_PERF";

    public PerfFactAttribute()
    {
        if (!Enabled)
        {
            Skip = $"Opt-in performance harness: set {Variable}=1 to run it (docs/performance-1x.md).";
        }
    }

    public static bool Enabled => Environment.GetEnvironmentVariable(Variable) == "1";
}
