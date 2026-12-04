namespace AdminKit;

/// <summary>Options of the audit log.</summary>
public sealed class AdminAuditOptions
{
    /// <summary>
    /// The smallest <see cref="RetentionDays"/> value. The database refuses to delete an entry
    /// that is newer than this, whatever the setting.
    /// </summary>
    public const int MinimumRetentionDays = 90;

    /// <summary>
    /// How many days an audit entry is kept. Null (the default) keeps every entry. A value turns on
    /// a daily job that deletes the older entries in batches and writes an <c>audit.retention</c>
    /// entry for each batch. From <see cref="MinimumRetentionDays"/> to 3,650.
    /// </summary>
    public int? RetentionDays { get; set; }
}
