namespace AdminKit.StoreBilling;

/// <summary>A StoreBilling call of the billing module failed or did not answer in time. Already logged.</summary>
internal sealed class BillingException(string operation, bool timedOut, Exception innerException)
    : Exception($"The billing operation {operation} {(timedOut ? "did not finish in time" : "failed")}.", innerException)
{
    /// <summary>The operation, for example <c>catalog.read</c>.</summary>
    public string Operation { get; } = operation;

    /// <summary>True when the call did not answer in the operation timeout.</summary>
    public bool TimedOut { get; } = timedOut;
}
