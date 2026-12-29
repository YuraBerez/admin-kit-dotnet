using StoreBilling;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling;

/// <summary>The kind of a catalog row.</summary>
internal enum CatalogItemKind
{
    /// <summary>A store product mapping.</summary>
    Product,

    /// <summary>An entitlement.</summary>
    Entitlement,

    /// <summary>A feature.</summary>
    Feature,
}

/// <summary>What a catalog change does with its row.</summary>
internal enum CatalogChangeOp
{
    /// <summary>Adds a row.</summary>
    Add,

    /// <summary>Changes the display name and the references of a row. The key (or the product tuple) does not change.</summary>
    Change,

    /// <summary>Removes a row.</summary>
    Remove,
}

/// <summary>A field of the catalog form with an invalid value.</summary>
internal enum CatalogInputError
{
    /// <summary>The product ID is empty or longer than 200 characters.</summary>
    ProductId,

    /// <summary>A Stripe add has a price ID (<c>price_...</c>) as the product ID.</summary>
    StripePriceAsProduct,

    /// <summary>A Stripe add has an offer ID; Stripe has no offers, so the row would never match.</summary>
    StripeOffer,

    /// <summary>A Paddle add has a product ID that is not a price ID (<c>pri_...</c>).</summary>
    PaddleNotPriceId,

    /// <summary>A Paddle add has an offer ID; Paddle has no offers, so the row would never match.</summary>
    PaddleOffer,

    /// <summary>The plan ID is longer than 200 characters.</summary>
    PlanId,

    /// <summary>The offer ID is longer than 200 characters.</summary>
    OfferId,

    /// <summary>The display name is longer than 200 characters.</summary>
    DisplayName,

    /// <summary>The key does not match the StoreBilling key rule.</summary>
    Key,

    /// <summary>A reference is not a valid key, is there twice, or a feature has references.</summary>
    References,

    /// <summary>The reason is longer than 500 characters.</summary>
    Reason,
}

/// <summary>The result of a catalog change.</summary>
internal enum CatalogSaveStatus
{
    /// <summary>The catalog is saved with the change.</summary>
    Saved,

    /// <summary>The catalog changed after the admin read it (stale version). Nothing is saved.</summary>
    Conflict,

    /// <summary>The row to change or remove is not in the catalog.</summary>
    NotFound,

    /// <summary>The key or the product tuple to add is already in the catalog.</summary>
    Duplicate,

    /// <summary>The row to remove is still referenced. <see cref="CatalogSaveResult.Detail"/> names the references.</summary>
    InUse,

    /// <summary>A reference names a key that is not in the catalog. <see cref="CatalogSaveResult.Detail"/> is the key.</summary>
    UnknownReference,

    /// <summary>StoreBilling refused the catalog. <see cref="CatalogSaveResult.Detail"/> is the SDK text.</summary>
    Invalid,
}

/// <summary>The result of a catalog change.</summary>
/// <param name="Status">The status.</param>
/// <param name="Detail">The names of the references (<see cref="CatalogSaveStatus.InUse"/>), the key (<see cref="CatalogSaveStatus.UnknownReference"/>) or the SDK text (<see cref="CatalogSaveStatus.Invalid"/>).</param>
internal sealed record CatalogSaveResult(CatalogSaveStatus Status, string? Detail = null);

/// <summary>
/// One change of the catalog, as the form gives it (docs/plans/subscriptions.md, section 6).
/// A product uses <see cref="Store"/>, <see cref="ProductId"/>, <see cref="PlanId"/> and
/// <see cref="OfferId"/>; an entitlement or a feature uses <see cref="Key"/>.
/// <see cref="References"/> are the entitlement keys of a product or the feature keys of an
/// entitlement.
/// </summary>
/// <param name="Kind">The kind of the row.</param>
/// <param name="Op">The operation.</param>
internal sealed record CatalogChange(CatalogItemKind Kind, CatalogChangeOp Op)
{
    /// <summary>The store of a product.</summary>
    public Store Store { get; init; }

    /// <summary>The store product ID of a product.</summary>
    public string? ProductId { get; init; }

    /// <summary>The plan ID of a product; empty or null matches any plan.</summary>
    public string? PlanId { get; init; }

    /// <summary>The offer ID of a product; empty or null matches any offer.</summary>
    public string? OfferId { get; init; }

    /// <summary>The key of an entitlement or a feature.</summary>
    public string? Key { get; init; }

    /// <summary>The display name; empty is none.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The entitlement keys of a product, or the feature keys of an entitlement.</summary>
    public IReadOnlyList<string> References { get; init; } = [];
}

/// <summary>Checks a <see cref="CatalogChange"/> and applies it to a catalog.</summary>
internal static class CatalogChanges
{
    /// <summary>The longest product, plan and offer ID and display name.</summary>
    public const int MaxTextLength = 200;

    /// <summary>The longest audit reason of a catalog change.</summary>
    public const int MaxReasonLength = 500;

    private const int MaxKeyLength = 64;

    /// <summary>
    /// Checks the change without the catalog: lengths, the key rule
    /// (<c>^[a-z0-9][a-z0-9._-]{0,63}$</c>, the StoreBilling rule) and the reason. Values are
    /// checked after a trim. Null when the input is valid.
    /// </summary>
    public static CatalogInputError? Check(CatalogChange change, string? reason)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Trim(reason) is { Length: > MaxReasonLength })
        {
            return CatalogInputError.Reason;
        }

        if (change.Kind == CatalogItemKind.Product)
        {
            if (Trim(change.ProductId) is not { Length: > 0 and <= MaxTextLength })
            {
                return CatalogInputError.ProductId;
            }

            if (Trim(change.PlanId) is { Length: > MaxTextLength })
            {
                return CatalogInputError.PlanId;
            }

            if (Trim(change.OfferId) is { Length: > MaxTextLength })
            {
                return CatalogInputError.OfferId;
            }

            // Only an add: an older Stripe row with a price ID as product ID stays editable.
            if (change.Store == Store.Stripe && change.Op == CatalogChangeOp.Add)
            {
                if (Trim(change.ProductId)!.StartsWith("price_", StringComparison.Ordinal))
                {
                    return CatalogInputError.StripePriceAsProduct;
                }

                if (Trim(change.OfferId) is not null)
                {
                    return CatalogInputError.StripeOffer;
                }
            }

            // Only an add, like Stripe: Paddle rows are keyed by the price ID (pri_...), and Paddle has no offers.
            if (change.Store == Store.Paddle && change.Op == CatalogChangeOp.Add)
            {
                if (!Trim(change.ProductId)!.StartsWith("pri_", StringComparison.Ordinal))
                {
                    return CatalogInputError.PaddleNotPriceId;
                }

                if (Trim(change.OfferId) is not null)
                {
                    return CatalogInputError.PaddleOffer;
                }
            }
        }
        else if (!IsKey(change.Key))
        {
            return CatalogInputError.Key;
        }

        if (change.Op != CatalogChangeOp.Remove && Trim(change.DisplayName) is { Length: > MaxTextLength })
        {
            return CatalogInputError.DisplayName;
        }

        var references = change.References ?? [];
        if ((change.Kind == CatalogItemKind.Feature && references.Count > 0)
            || references.Any(r => !IsKey(r))
            || references.Distinct(StringComparer.Ordinal).Count() != references.Count)
        {
            return CatalogInputError.References;
        }

        return null;
    }

    /// <summary>Trims the values of a valid change: an empty plan, offer or display name becomes null. A remove keeps only the identity.</summary>
    public static CatalogChange Normalize(CatalogChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var remove = change.Op == CatalogChangeOp.Remove;
        return change.Kind == CatalogItemKind.Product
            ? new CatalogChange(change.Kind, change.Op)
            {
                Store = change.Store,
                ProductId = Trim(change.ProductId),
                PlanId = Trim(change.PlanId),
                OfferId = Trim(change.OfferId),
                DisplayName = remove ? null : Trim(change.DisplayName),
                References = remove ? [] : [.. change.References ?? []],
            }
            : new CatalogChange(change.Kind, change.Op)
            {
                Key = change.Key,
                DisplayName = remove ? null : Trim(change.DisplayName),
                References = remove ? [] : [.. change.References ?? []],
            };
    }

    /// <summary>A trimmed reason, or null for an empty one.</summary>
    public static string? Reason(string? reason) => Trim(reason);

    /// <summary>The names of the rows that reference a row: the entitlements of a feature, or the products of an entitlement. Empty for a product.</summary>
    public static IReadOnlyList<string> UsedBy(EntitlementCatalog catalog, CatalogItemKind kind, string key)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return kind switch
        {
            CatalogItemKind.Feature => [.. catalog.Entitlements.Where(e => e.FeatureKeys.Contains(key, StringComparer.Ordinal)).Select(e => e.Key)],
            CatalogItemKind.Entitlement => [.. catalog.Products.Where(p => p.EntitlementKeys.Contains(key, StringComparer.Ordinal)).Select(p => p.Product.ProductId)],
            _ => [],
        };
    }

    /// <summary>
    /// Applies a normalized change to <paramref name="current"/> and builds the new catalog with
    /// <see cref="EntitlementCatalog.Create"/>. On a failure the catalog is null.
    /// </summary>
    public static (CatalogSaveResult Result, EntitlementCatalog? Catalog) Apply(EntitlementCatalog current, CatalogChange change)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(change);
        var features = current.Features.ToList();
        var entitlements = current.Entitlements.ToList();
        var products = current.Products.ToList();

        var failure = change.Kind switch
        {
            CatalogItemKind.Feature => Edit(features, f => f.Key == change.Key, () => new FeatureDefinition(change.Key!) { DisplayName = change.DisplayName }, change, current),
            CatalogItemKind.Entitlement => CheckReferences(change, features.Select(f => f.Key))
                ?? Edit(entitlements, e => e.Key == change.Key, () => new EntitlementDefinition(change.Key!) { DisplayName = change.DisplayName, FeatureKeys = change.References }, change, current),
            _ => CheckReferences(change, entitlements.Select(e => e.Key))
                ?? Edit(products, p => p.Product == ProductOf(change), () => new ProductMapping(ProductOf(change)) { DisplayName = change.DisplayName, EntitlementKeys = change.References }, change, current),
        };
        if (failure is not null)
        {
            return (failure, null);
        }

        try
        {
            return (new CatalogSaveResult(CatalogSaveStatus.Saved), EntitlementCatalog.Create(features, entitlements, products));
        }
        catch (StoreConfigurationException ex)
        {
            return (new CatalogSaveResult(CatalogSaveStatus.Invalid, ex.Message), null);
        }
    }

    /// <summary>The row of the change in <paramref name="catalog"/> as an audit shape, or null when it is not there.</summary>
    public static object? Find(EntitlementCatalog catalog, CatalogChange change)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(change);
        return change.Kind switch
        {
            CatalogItemKind.Feature => catalog.Features.FirstOrDefault(f => f.Key == change.Key) is { } f ? Item(f) : null,
            CatalogItemKind.Entitlement => catalog.Entitlements.FirstOrDefault(e => e.Key == change.Key) is { } e ? Item(e) : null,
            _ => catalog.Products.FirstOrDefault(p => p.Product == ProductOf(change)) is { } p ? Item(p) : null,
        };
    }

    /// <summary>The row after a normalized add or change, as an audit shape; null for a remove.</summary>
    public static object? After(CatalogChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change.Op == CatalogChangeOp.Remove
            ? null
            : change.Kind switch
            {
                CatalogItemKind.Feature => Item(new FeatureDefinition(change.Key!) { DisplayName = change.DisplayName }),
                CatalogItemKind.Entitlement => Item(new EntitlementDefinition(change.Key!) { DisplayName = change.DisplayName, FeatureKeys = change.References }),
                _ => Item(new ProductMapping(ProductOf(change)) { DisplayName = change.DisplayName, EntitlementKeys = change.References }),
            };
    }

    /// <summary>The audit value of a catalog change: <c>{ kind, op, item }</c> (plan section 8).</summary>
    public static object Shape(CatalogChange change, object? item) => new
    {
        kind = change.Kind.ToString().ToLowerInvariant(),
        op = change.Op.ToString().ToLowerInvariant(),
        item,
    };

    /// <summary>The product of a normalized product change.</summary>
    public static ProductRef ProductOf(CatalogChange change) =>
        new() { Store = change.Store, ProductId = change.ProductId!, PlanId = change.PlanId, OfferId = change.OfferId };

    private static object Item(FeatureDefinition f) => new { key = f.Key, displayName = f.DisplayName };

    private static object Item(EntitlementDefinition e) => new { key = e.Key, displayName = e.DisplayName, features = e.FeatureKeys };

    private static object Item(ProductMapping p) => new
    {
        store = p.Product.Store.ToString(),
        productId = p.Product.ProductId,
        planId = p.Product.PlanId,
        offerId = p.Product.OfferId,
        displayName = p.DisplayName,
        entitlements = p.EntitlementKeys,
    };

    private static CatalogSaveResult? CheckReferences(CatalogChange change, IEnumerable<string> known)
    {
        var keys = known.ToHashSet(StringComparer.Ordinal);
        return change.References.FirstOrDefault(r => !keys.Contains(r)) is { } unknown
            ? new CatalogSaveResult(CatalogSaveStatus.UnknownReference, unknown)
            : null;
    }

    private static CatalogSaveResult? Edit<T>(List<T> rows, Predicate<T> match, Func<T> build, CatalogChange change, EntitlementCatalog current)
    {
        var index = rows.FindIndex(match);
        switch (change.Op)
        {
            case CatalogChangeOp.Add when index >= 0:
                return new CatalogSaveResult(CatalogSaveStatus.Duplicate);
            case CatalogChangeOp.Add:
                rows.Add(build());
                return null;
            case CatalogChangeOp.Change or CatalogChangeOp.Remove when index < 0:
                return new CatalogSaveResult(CatalogSaveStatus.NotFound);
            case CatalogChangeOp.Change:
                rows[index] = build();
                return null;
            default:
                if (change.Kind != CatalogItemKind.Product && UsedBy(current, change.Kind, change.Key!) is { Count: > 0 } usedBy)
                {
                    return new CatalogSaveResult(CatalogSaveStatus.InUse, string.Join(", ", usedBy));
                }

                rows.RemoveAt(index);
                return null;
        }
    }

    /// <summary>True when the key matches the StoreBilling key rule (<c>^[a-z0-9][a-z0-9._-]{0,63}$</c>).</summary>
    public static bool IsValidKey(string? key) => IsKey(key);

    private static bool IsKey(string? key) =>
        key is { Length: > 0 and <= MaxKeyLength }
        && key[0] is (>= 'a' and <= 'z') or (>= '0' and <= '9')
        && key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-');

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
