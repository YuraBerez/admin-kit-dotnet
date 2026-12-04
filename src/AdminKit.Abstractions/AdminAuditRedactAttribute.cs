namespace AdminKit;

/// <summary>
/// Marks a property or a field whose value the audit log never stores. The value is written as
/// <c>***</c>, and its getter is not called.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AdminAuditRedactAttribute : Attribute;
