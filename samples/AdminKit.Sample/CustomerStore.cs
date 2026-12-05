using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace AdminKit.Sample;

/// <summary>
/// The store of the user type <c>customer</c>, over an EF Core table. It implements every
/// capability interface: edit, email change, password reset and block. AdminKit resolves it in a
/// new scope for each call, so the context lives for one call.
/// </summary>
public sealed partial class CustomerStore(SampleDbContext db, ILogger<CustomerStore> logger)
    : IAdminUserProfileStore, IAdminUserEmailStore, IAdminUserPasswordStore, IAdminUserBlockStore
{
    /// <summary>The fields of a customer next to the name and the email.</summary>
    public static IReadOnlyList<AdminUserField> Fields { get; } =
    [
        new() { Key = "plan", Label = "Plan", Kind = AdminUserFieldKind.Choice, ShowInList = true, Filterable = true, Sortable = true, Editable = true, Required = true, AuditValues = true, Choices = [new("free", "Free"), new("pro", "Pro")] },
        new() { Key = "phone", Label = "Phone", Kind = AdminUserFieldKind.Phone, Editable = true },
        new() { Key = "marketing_opt_in", Label = "Marketing messages", Kind = AdminUserFieldKind.Boolean, Editable = true },
    ];

    /// <inheritdoc />
    public async Task<AdminUserList> SearchAsync(AdminUserQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var customers = db.Customers.AsNoTracking();
        if (query.Search is { Length: > 0 } search)
        {
            customers = customers.Where(c => EF.Functions.ILike(c.Name, $"%{Escape(search)}%") || EF.Functions.ILike(c.Email, $"%{Escape(search)}%"));
        }

        if (query.Blocked is { } blocked)
        {
            customers = customers.Where(c => c.IsBlocked == blocked);
        }

        if (query.Filters.TryGetValue("plan", out var plan))
        {
            var value = Convert.ToString(plan, CultureInfo.InvariantCulture);
            customers = customers.Where(c => c.Plan == value);
        }

        customers = (query.SortBy, query.SortDescending) switch
        {
            ("plan", false) => customers.OrderBy(c => c.Plan).ThenBy(c => c.Id),
            ("plan", true) => customers.OrderByDescending(c => c.Plan).ThenBy(c => c.Id),
            ("email", false) => customers.OrderBy(c => c.Email),
            ("email", true) => customers.OrderByDescending(c => c.Email),
            ("created_at", false) => customers.OrderBy(c => c.CreatedAt),
            ("created_at", true) => customers.OrderByDescending(c => c.CreatedAt),
            (_, true) => customers.OrderByDescending(c => c.Name).ThenBy(c => c.Id),
            _ => customers.OrderBy(c => c.Name).ThenBy(c => c.Id),
        };

        var total = await customers.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var page = await customers.Skip(query.PageIndex * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminUserList
        {
            Items = [.. page.Select(c => new AdminUserSummary
            {
                Id = Id(c),
                DisplayName = c.Name,
                Email = c.Email,
                IsBlocked = c.IsBlocked,
                CreatedAt = c.CreatedAt,
                Values = new Dictionary<string, object?> { ["plan"] = c.Plan },
            })],
            TotalCount = total,
        };
    }

    /// <inheritdoc />
    public async Task<AdminUserDetails?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        var customer = await LoadAsync(userId, track: false, cancellationToken).ConfigureAwait(false);
        return customer is null
            ? null
            : new AdminUserDetails
            {
                Id = Id(customer),
                DisplayName = customer.Name,
                Email = customer.Email,
                PendingEmail = customer.PendingEmail,
                IsBlocked = customer.IsBlocked,
                CreatedAt = customer.CreatedAt,
                Version = customer.Version.ToString(CultureInfo.InvariantCulture),
                Values = new Dictionary<string, object?>
                {
                    ["plan"] = customer.Plan,
                    ["phone"] = customer.Phone,
                    ["marketing_opt_in"] = customer.MarketingOptIn,
                },
            };
    }

    /// <inheritdoc />
    public async Task<AdminUserResult> UpdateProfileAsync(AdminUserProfileChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var customer = await LoadAsync(change.UserId, track: true, cancellationToken).ConfigureAwait(false);
        if (customer is null)
        {
            return AdminUserResult.NotFound();
        }

        // The form shows the version it loaded. EF Core writes "WHERE Version = <that value>", so a
        // save that another admin made first changes no row and gives a conflict (see SaveAsync).
        if (!int.TryParse(change.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var loadedVersion))
        {
            return AdminUserResult.Conflict();
        }

        db.Entry(customer).Property(c => c.Version).OriginalValue = loadedVersion;

        // Only the changed fields arrive, and only editable ones that passed the field rules.
        foreach (var (key, value) in change.Changes)
        {
            switch (key)
            {
                case "plan":
                    customer.Plan = (string)value!;
                    break;
                case "phone":
                    customer.Phone = (string?)value;
                    break;
                case "marketing_opt_in":
                    customer.MarketingOptIn = (bool)value!;
                    break;
            }
        }

        customer.Version = loadedVersion + 1;
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AdminUserResult> RequestEmailChangeAsync(AdminUserEmailChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var customer = await LoadAsync(change.UserId, track: true, cancellationToken).ConfigureAwait(false);
        if (customer is null)
        {
            return AdminUserResult.NotFound();
        }

        if (await db.Customers.AnyAsync(c => c.Email == change.NewEmail, cancellationToken).ConfigureAwait(false))
        {
            return AdminUserResult.Rejected("This email address is already used.");
        }

        // A real store sends a confirmation message to the new address and changes Email only after
        // the customer confirms. The sample keeps the address as pending.
        customer.PendingEmail = change.NewEmail;
        customer.Version++;
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AdminUserResult> SendPasswordResetAsync(AdminUserPasswordReset request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await LoadAsync(request.UserId, track: false, cancellationToken).ConfigureAwait(false) is null)
        {
            return AdminUserResult.NotFound();
        }

        // A real store creates a reset token and sends the message to the confirmed address. The
        // token never goes back to AdminKit. The sample only logs that it would send.
        LogPasswordReset(request.UserId);
        return AdminUserResult.Success();
    }

    /// <inheritdoc />
    public async Task<AdminUserResult> SetBlockedAsync(AdminUserBlockChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var customer = await LoadAsync(change.UserId, track: true, cancellationToken).ConfigureAwait(false);
        if (customer is null)
        {
            return AdminUserResult.NotFound();
        }

        if (customer.IsBlocked == change.Blocked)
        {
            return AdminUserResult.Conflict();
        }

        // A real store also ends the sessions and refresh tokens of the customer.
        customer.IsBlocked = change.Blocked;
        customer.Version++;
        return await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sample: a password reset message would go to customer {CustomerId}.")]
    private partial void LogPasswordReset(string customerId);

    private async Task<AdminUserResult> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminUserResult.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            // The row changed (or was deleted) since it was loaded.
            return AdminUserResult.Conflict();
        }
    }

    private static string Id(Customer customer) => customer.Id.ToString(CultureInfo.InvariantCulture);

    private static string Escape(string search) => search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private async Task<Customer?> LoadAsync(string userId, bool track, CancellationToken cancellationToken)
    {
        // An ID that is not a number cannot be a customer: "not found", never an error.
        if (!int.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        var customers = track ? db.Customers : db.Customers.AsNoTracking();
        return await customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false);
    }
}
