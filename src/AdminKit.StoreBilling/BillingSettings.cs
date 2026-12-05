namespace AdminKit.StoreBilling;

/// <summary>The settings of the billing module, fixed when <c>AddStoreBilling</c> returns.</summary>
/// <param name="SubjectTypes">The StoreBilling subject type of each mapped AdminKit user type.</param>
/// <param name="OperationTimeout">The timeout of one StoreBilling call.</param>
/// <param name="UserTypes">The mapped user types in the order of the <c>MapUserType</c> calls.</param>
/// <param name="DeadLetterStore">The <see cref="IAdminBillingDeadLetterStore"/> implementation of <c>UseDeadLetters</c>, or null.</param>
internal sealed record BillingSettings(IReadOnlyDictionary<string, string> SubjectTypes, TimeSpan OperationTimeout, IReadOnlyList<string> UserTypes, Type? DeadLetterStore = null);
