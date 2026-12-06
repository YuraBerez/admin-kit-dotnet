using Microsoft.EntityFrameworkCore;

namespace AdminKit.TestHost;

/// <summary>
/// A domain entity of a host in the Clean Architecture style: private setters, a private
/// constructor, and changes only through its methods, which keep the rules. The admin writes it
/// through <see cref="SupplierAdminHandler"/> and the application service <see cref="SupplierCommands"/>.
/// </summary>
public sealed class Supplier
{
    private Supplier()
    {
    }

    /// <summary>The key.</summary>
    public Guid Id { get; private set; }

    /// <summary>The name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The contact email, or null.</summary>
    public string? Email { get; private set; }

    /// <summary>True after an archive (the soft delete of the admin).</summary>
    public bool Archived { get; private set; }

    /// <summary>The ID of the admin of the last change (from <see cref="IAdminContext"/>).</summary>
    public string? ChangedBy { get; private set; }

    /// <summary>Registers a supplier.</summary>
    /// <param name="name">The name.</param>
    /// <param name="email">The email, or null.</param>
    /// <param name="by">The actor.</param>
    /// <returns>The supplier.</returns>
    public static Supplier Register(string name, string? email, string by)
    {
        var supplier = new Supplier { Id = Guid.NewGuid() };
        supplier.Rename(name, by);
        supplier.Email = email;
        return supplier;
    }

    /// <summary>Changes the name. A name that starts with "Blocked" breaks a domain rule.</summary>
    /// <param name="name">The name.</param>
    /// <param name="by">The actor.</param>
    public void Rename(string name, string by)
    {
        if (name.StartsWith("Blocked", StringComparison.Ordinal))
        {
            throw new SupplierRuleException("name", "This name is blocked.");
        }

        Name = name;
        ChangedBy = by;
    }

    /// <summary>Changes the email.</summary>
    /// <param name="email">The email, or null.</param>
    /// <param name="by">The actor.</param>
    public void ChangeEmail(string? email, string by)
    {
        Email = email;
        ChangedBy = by;
    }

    /// <summary>Archives the supplier.</summary>
    /// <param name="by">The actor.</param>
    public void Archive(string by)
    {
        Archived = true;
        ChangedBy = by;
    }
}

/// <summary>A domain rule of a supplier failed.</summary>
/// <param name="field">The field of the rule.</param>
/// <param name="message">The message.</param>
public sealed class SupplierRuleException(string field, string message) : Exception(message)
{
    /// <summary>The field of the rule.</summary>
    public string Field { get; } = field;
}

/// <summary>The application service of the suppliers: one unit of work (one save) per command.</summary>
/// <param name="db">The context.</param>
public sealed class SupplierCommands(TestShopDbContext db)
{
    /// <summary>The name that makes the store fail (the test of a handler that throws).</summary>
    public const string FailingName = "Boom";

    /// <summary>Registers a supplier and returns its key.</summary>
    public async Task<Guid> RegisterAsync(string name, string? email, string by, CancellationToken cancellationToken)
    {
        Fail(name);
        var supplier = Supplier.Register(name, email, by);
        db.Add(supplier);
        await db.SaveChangesAsync(cancellationToken);
        return supplier.Id;
    }

    /// <summary>Changes a supplier; false when it does not exist or is archived.</summary>
    public async Task<bool> ChangeAsync(Guid id, string? name, bool setEmail, string? email, string by, CancellationToken cancellationToken)
    {
        var supplier = await db.Set<Supplier>().SingleOrDefaultAsync(s => s.Id == id && !s.Archived, cancellationToken);
        if (supplier is null)
        {
            return false;
        }

        if (name is not null)
        {
            Fail(name);
            supplier.Rename(name, by);
        }

        if (setEmail)
        {
            supplier.ChangeEmail(email, by);
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Archives a supplier; false when it does not exist or is archived.</summary>
    public async Task<bool> ArchiveAsync(Guid id, string by, CancellationToken cancellationToken)
    {
        var supplier = await db.Set<Supplier>().SingleOrDefaultAsync(s => s.Id == id && !s.Archived, cancellationToken);
        if (supplier is null)
        {
            return false;
        }

        supplier.Archive(by);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static void Fail(string name)
    {
        if (name == FailingName)
        {
            throw new InvalidOperationException("The supplier store is not available.");
        }
    }
}

/// <summary>
/// The admin write hook of the suppliers: it maps the admin change to the application commands
/// and the domain rule failures to results. A delete with the reason "Keep" is refused.
/// </summary>
/// <param name="commands">The application service.</param>
/// <param name="admin">The admin of the call.</param>
public sealed class SupplierAdminHandler(SupplierCommands commands, IAdminContext admin) : IAdminEntityHandler<Supplier>
{
    /// <inheritdoc />
    public async Task<AdminEntityResult> CreateAsync(AdminEntityChange<Supplier> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            var id = await commands.RegisterAsync((string)change.Values["name"]!, change.Values.GetValueOrDefault("email") as string, admin.Actor.Id, cancellationToken);
            return AdminEntityResult.Success(id.ToString("D"));
        }
        catch (SupplierRuleException ex)
        {
            return AdminEntityResult.Invalid(new Dictionary<string, string> { [ex.Field] = ex.Message });
        }
    }

    /// <inheritdoc />
    public async Task<AdminEntityResult> UpdateAsync(AdminEntityChange<Supplier> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            var changed = await commands.ChangeAsync(
                Guid.Parse(change.Id!),
                change.Values.TryGetValue("name", out var name) ? (string?)name : null,
                change.Values.TryGetValue("email", out var email),
                email as string,
                admin.Actor.Id,
                cancellationToken);
            return changed ? AdminEntityResult.Success() : AdminEntityResult.NotFound();
        }
        catch (SupplierRuleException ex)
        {
            return AdminEntityResult.Invalid(new Dictionary<string, string> { [ex.Field] = ex.Message });
        }
    }

    /// <inheritdoc />
    public async Task<AdminEntityResult> DeleteAsync(AdminEntityChange<Supplier> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Reason == "Keep")
        {
            return AdminEntityResult.Rejected("A supplier with open orders cannot be archived.");
        }

        return await commands.ArchiveAsync(Guid.Parse(change.Id!), admin.Actor.Id, cancellationToken) ? AdminEntityResult.Success() : AdminEntityResult.NotFound();
    }
}
