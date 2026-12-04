namespace AdminKit.Data;

/// <summary>A row of <c>admin.settings</c>: one admin or module setting as JSON.</summary>
internal sealed class AdminSetting
{
    public required string Key { get; set; }

    /// <summary>The value as JSON text, stored as <c>jsonb</c>.</summary>
    public required string Value { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The actor ID, for example an admin ID or <c>system:cli</c>.</summary>
    public required string UpdatedBy { get; set; }
}
