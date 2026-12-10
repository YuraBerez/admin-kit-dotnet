using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AdminKit.Data;

/// <summary>
/// The Data Protection key ring in <c>admin.data_protection_keys</c> (SQLite:
/// <c>admin_data_protection_keys</c>; <see cref="AdminKitOptions.StoreDataProtectionKeysInAdminSchema"/>).
/// Data Protection calls it synchronously, so it uses a context on the AdminKit data source, outside
/// any unit of work. The context gives the table name of the provider.
/// </summary>
internal sealed class AdminKitXmlRepository(AdminKitDataSource dataSource, IOptions<AdminKitOptions> options) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var context = CreateContext();
        return [.. context.DataProtectionKeys.AsNoTracking().OrderBy(k => k.Id).Select(k => k.Xml).AsEnumerable().Select(x => XElement.Parse(x))];
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var context = CreateContext();
        context.DataProtectionKeys.Add(new DataProtectionKey { FriendlyName = friendlyName, Xml = element.ToString(SaveOptions.DisableFormatting) });
        context.SaveChanges();
    }

    private AdminKitDbContext CreateContext() =>
        new(AdminKitDbContextOptions.Create(AdminKitDataSource.DialectOf(options.Value), dataSource.DataSource, loggerFactory: null));
}

/// <summary>
/// Sets <see cref="KeyManagementOptions.XmlRepository"/> to <see cref="AdminKitXmlRepository"/>
/// when the opt-in is on. It runs after the host's configuration, so a host repository
/// (<c>PersistKeysTo...</c>) is found and stops the start instead of being replaced silently.
/// </summary>
internal sealed class AdminKitKeyStoreSetup(IOptions<AdminKitOptions> options, AdminKitDataSource dataSource) : IPostConfigureOptions<KeyManagementOptions>
{
    public void PostConfigure(string? name, KeyManagementOptions keyManagement)
    {
        ArgumentNullException.ThrowIfNull(keyManagement);
        if (!options.Value.StoreKeysInAdminSchema || keyManagement.XmlRepository is AdminKitXmlRepository)
        {
            return;
        }

        if (keyManagement.XmlRepository is not null)
        {
            throw new InvalidOperationException(
                "AdminKit: StoreDataProtectionKeysInAdminSchema() is on, and the host also set a Data Protection key repository (PersistKeysTo...). Use one of them.");
        }

        keyManagement.XmlRepository = new AdminKitXmlRepository(dataSource, options);
    }
}
