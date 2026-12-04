using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace AdminKit.Data;

/// <summary>
/// The Data Protection key ring in <c>admin.data_protection_keys</c>
/// (<see cref="AdminKitOptions.StoreDataProtectionKeysInAdminSchema"/>). Data Protection calls it
/// synchronously, so it uses a plain connection of the AdminKit data source, outside any unit of work.
/// </summary>
internal sealed class AdminKitXmlRepository(AdminKitDataSource dataSource) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = dataSource.DataSource.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT xml FROM admin.data_protection_keys ORDER BY id";
        using var reader = command.ExecuteReader();
        var elements = new List<XElement>();
        while (reader.Read())
        {
            elements.Add(XElement.Parse(reader.GetString(0)));
        }

        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var connection = dataSource.DataSource.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO admin.data_protection_keys (friendly_name, xml) VALUES ($1, $2)";
        var name = command.CreateParameter();
        name.Value = (object?)friendlyName ?? DBNull.Value;
        command.Parameters.Add(name);
        var xml = command.CreateParameter();
        xml.Value = element.ToString(SaveOptions.DisableFormatting);
        command.Parameters.Add(xml);
        command.ExecuteNonQuery();
    }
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

        keyManagement.XmlRepository = new AdminKitXmlRepository(dataSource);
    }
}
