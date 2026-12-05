using Microsoft.AspNetCore.Components;
using MudBlazor;
using StoreBilling.Entitlements;

namespace AdminKit.StoreBilling.Pages;

/// <summary>
/// What the catalog page gives its open <see cref="CatalogEditForm"/> (a cascading value): the
/// catalog that the page shows, the start values of the form, a reload of the page with a notice,
/// and the close of the form.
/// </summary>
internal sealed record CatalogEditRequest(
    EntitlementCatalog Catalog,
    CatalogChange Start,
    EventCallback<(string Notice, Severity Severity)> Reload,
    EventCallback Close);
