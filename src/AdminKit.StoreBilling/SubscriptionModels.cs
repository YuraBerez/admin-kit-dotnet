using System.Globalization;
using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>One page of a list of the subscriptions tab.</summary>
/// <typeparam name="T">The row type.</typeparam>
/// <param name="Items">The rows of the page.</param>
/// <param name="PageIndex">The zero-based page index.</param>
/// <param name="HasMore">True when a next page exists.</param>
internal sealed record BillingPage<T>(IReadOnlyList<T> Items, int PageIndex, bool HasMore);

/// <summary>The access of a user now, without a store key or an account token (plan section 6, card 1).</summary>
/// <param name="Entitlements">The active entitlements.</param>
/// <param name="Features">The features of the active entitlements, sorted.</param>
/// <param name="UnknownEntitlementKeys">The keys that grants name but that are not in the catalog, sorted.</param>
internal sealed record AccessView(IReadOnlyList<AccessRow> Entitlements, IReadOnlyList<string> Features, IReadOnlyList<string> UnknownEntitlementKeys);

/// <summary>One active entitlement.</summary>
/// <param name="Key">The entitlement key.</param>
/// <param name="EndsAt">The end of the access; null: no end.</param>
/// <param name="FromStore">True when a store purchase gives it.</param>
/// <param name="FromManual">True when a manual grant gives it.</param>
internal sealed record AccessRow(string Key, DateTimeOffset? EndsAt, bool FromStore, bool FromManual);

/// <summary>
/// One store purchase or subscription as the tab shows it (plan sections 6 and 10). The account
/// token is not here. A Google Play store key is a purchase token: only its last 4 characters are
/// here, and <see cref="StoreKeyMasked"/> is true.
/// </summary>
internal sealed record StoreGrantRow
{
    /// <summary>The number of characters of a Google Play key that the tab shows.</summary>
    public const int VisibleKeyCharacters = 4;

    /// <summary>A Google Play key shorter than this shows no characters.</summary>
    public const int MinMaskedKeyLength = 12;

    public required Store Store { get; init; }

    public required StoreEnvironment Environment { get; init; }

    public required GrantKind Kind { get; init; }

    public required IReadOnlyList<LineItem> Items { get; init; }

    public SubscriptionStatus? SubscriptionStatus { get; init; }

    public PurchaseState? PurchaseState { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public DateTimeOffset? GracePeriodEndsAt { get; init; }

    /// <summary>The result of <see cref="StoreGrant.GrantsAccess"/> at the time of the read.</summary>
    public required bool GivesAccess { get; init; }

    /// <summary>True when another purchase replaced this one.</summary>
    public required bool Replaced { get; init; }

    public required DateTimeOffset ObservedAt { get; init; }

    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>The store key; for Google Play only its last characters (can be empty).</summary>
    public required string StoreKey { get; init; }

    /// <summary>True for Google Play: <see cref="StoreKey"/> is a part of a purchase token.</summary>
    public required bool StoreKeyMasked { get; init; }

    /// <summary>Makes the row of a store grant. Only here does a store key become text for the UI.</summary>
    public static StoreGrantRow From(StoreGrant grant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var masked = grant.Store == Store.GooglePlay;
        return new StoreGrantRow
        {
            Store = grant.Store,
            Environment = grant.Environment,
            Kind = grant.Kind,
            Items = grant.Items,
            SubscriptionStatus = grant.SubscriptionStatus,
            PurchaseState = grant.PurchaseState,
            ExpiresAt = grant.ExpiresAt,
            GracePeriodEndsAt = grant.GracePeriodEndsAt,
            GivesAccess = grant.GrantsAccess(now),
            Replaced = grant.SupersededBy is not null,
            ObservedAt = grant.ObservedAt,
            UpdatedAt = grant.UpdatedAt,
            StoreKey = masked ? Mask(grant.StoreKey) : grant.StoreKey,
            StoreKeyMasked = masked,
        };
    }

    private static string Mask(string key) =>
        key.Length < MinMaskedKeyLength ? string.Empty : key[^VisibleKeyCharacters..];
}

/// <summary>The state of a manual grant at one moment.</summary>
internal enum ManualGrantState
{
    /// <summary>The grant gives access now.</summary>
    Active,

    /// <summary>The grant starts later.</summary>
    Scheduled,

    /// <summary>The window of the grant is over.</summary>
    Ended,

    /// <summary>Someone revoked the grant.</summary>
    Revoked,
}

/// <summary>One manual grant with its state at the time of the read.</summary>
/// <param name="Grant">The grant.</param>
/// <param name="State">Its state.</param>
internal sealed record ManualGrantRow(ManualGrant Grant, ManualGrantState State)
{
    /// <summary>True when a revoke can apply: the grant is active or scheduled.</summary>
    public bool CanRevoke => State is ManualGrantState.Active or ManualGrantState.Scheduled;

    /// <summary>The state from the SDK rules: <see cref="ManualGrant.IsActive"/>, the start, the end and the revoke time.</summary>
    public static ManualGrantRow From(ManualGrant grant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var state = grant.RevokedAt is not null ? ManualGrantState.Revoked
            : grant.IsActive(now) ? ManualGrantState.Active
            : grant.StartsAt > now ? ManualGrantState.Scheduled
            : ManualGrantState.Ended;
        return new ManualGrantRow(grant, state);
    }
}

/// <summary>A field of the grant or revoke form with an invalid value.</summary>
internal enum GrantInputError
{
    /// <summary>No entitlement, or the key breaks the StoreBilling key rule.</summary>
    Entitlement,

    /// <summary>The start is in the past by more than one minute.</summary>
    Start,

    /// <summary>The end is not after the start.</summary>
    End,

    /// <summary>The reason is empty or longer than 500 characters after trim.</summary>
    Reason,
}

/// <summary>The result of a grant or a revoke.</summary>
internal enum GrantWriteStatus
{
    /// <summary>The grant is created or revoked.</summary>
    Done,

    /// <summary>The user type has no mapping, or the grant is not a grant of this user.</summary>
    NotFound,

    /// <summary>The grant is already revoked.</summary>
    Conflict,

    /// <summary>StoreBilling refused the grant (for example a parallel catalog change removed the entitlement).</summary>
    Invalid,
}

/// <summary>The result of a grant or a revoke.</summary>
/// <param name="Status">The status.</param>
/// <param name="Grant">The created grant, or the grant before the revoke; null when nothing was written.</param>
internal sealed record GrantWriteResult(GrantWriteStatus Status, ManualGrant? Grant = null);

/// <summary>The input checks of a grant and a revoke (plan section 7). They write no audit entry.</summary>
internal static class GrantInput
{
    /// <summary>The reason limit of StoreBilling (an internal SDK constant, gap G4).</summary>
    public const int MaxReasonLength = 500;

    /// <summary>How far in the past a start may be (the time the admin needs to fill the form).</summary>
    public static readonly TimeSpan StartTolerance = TimeSpan.FromMinutes(1);

    /// <summary>The page size of the lists of the tab.</summary>
    public const int PageSize = 25;

    /// <summary>The page size of the revoke ownership lookup.</summary>
    public const int LookupPageSize = 100;

    /// <summary>The most pages of the revoke ownership lookup (gap G2: at most 1,000 grants).</summary>
    public const int LookupPages = 10;

    /// <summary>The first invalid field of a grant, or null. A null start means now.</summary>
    public static GrantInputError? CheckGrant(string? entitlement, DateTimeOffset? startsAt, DateTimeOffset? endsAt, string? reason, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(entitlement) || !CatalogChanges.IsValidKey(entitlement))
        {
            return GrantInputError.Entitlement;
        }

        if (startsAt is { } start && start < now - StartTolerance)
        {
            return GrantInputError.Start;
        }

        if (endsAt is { } end && end <= (startsAt ?? now))
        {
            return GrantInputError.End;
        }

        return CheckReason(reason);
    }

    /// <summary><see cref="GrantInputError.Reason"/> when the reason is empty or longer than 500 characters after trim.</summary>
    public static GrantInputError? CheckReason(string? reason) =>
        reason?.Trim() is { Length: > 0 and <= MaxReasonLength } ? null : GrantInputError.Reason;

    /// <summary>The format of a time field of the grant form (UTC).</summary>
    public const string TimeFormat = "yyyy-MM-dd HH:mm";

    /// <summary>A time as the tab shows it: UTC, as the users pages.</summary>
    public static string Format(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    /// <summary>Reads a time field (<see cref="TimeFormat"/>, UTC). False when the text is not such a time.</summary>
    public static bool TryParse(string? text, out DateTimeOffset time)
    {
        var ok = DateTime.TryParseExact(text?.Trim(), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value);
        time = ok ? new DateTimeOffset(value, TimeSpan.Zero) : default;
        return ok;
    }

    /// <summary>The actor ID that StoreBilling keeps in <c>GrantedBy</c> and <c>RevokedBy</c>: <c>admin:&lt;admin ID&gt;</c>.</summary>
    public static string Actor(IAdminContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return "admin:" + context.Actor.Id;
    }
}
