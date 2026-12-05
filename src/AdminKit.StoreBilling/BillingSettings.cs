namespace AdminKit.StoreBilling;

/// <summary>The settings of the billing module, fixed when <c>AddStoreBilling</c> returns.</summary>
/// <param name="SubjectTypes">The StoreBilling subject type of each mapped AdminKit user type.</param>
/// <param name="OperationTimeout">The timeout of one StoreBilling call.</param>
internal sealed record BillingSettings(IReadOnlyDictionary<string, string> SubjectTypes, TimeSpan OperationTimeout);
