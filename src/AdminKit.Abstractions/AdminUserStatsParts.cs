namespace AdminKit;

/// <summary>The parts of <see cref="IAdminUserStatsStore"/> that a store can answer. A widget hides a tile whose part is missing.</summary>
[Flags]
public enum AdminUserStatsParts
{
    /// <summary>No part.</summary>
    None = 0,

    /// <summary>The creation time: <see cref="IAdminUserStatsStore.CountCreatedAsync"/>, <see cref="IAdminUserStatsStore.CountCreatedPerDayAsync"/> and <see cref="IAdminUserStatsStore.LatestCreatedAsync"/>.</summary>
    Created = 1,

    /// <summary>The last sign-in time: <see cref="IAdminUserStatsStore.CountActiveAsync"/>.</summary>
    LastSignIn = 2,

    /// <summary>The blocked users: <see cref="IAdminUserStatsStore.CountBlockedAsync"/>.</summary>
    Blocked = 4,

    /// <summary>The users with an unconfirmed email: <see cref="IAdminUserStatsStore.CountUnconfirmedEmailAsync"/>.</summary>
    EmailConfirmation = 8,
}
