using System.Net;
using System.Net.Sockets;
using AdminKit.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AdminKit.Data;

/// <summary>
/// The audit IP address as 16 bytes, for databases without a network type (SQL Server
/// <c>varbinary(16)</c>, SQLite <c>BLOB</c>). An IPv4 address is stored in the IPv4-mapped IPv6 form
/// and read back as IPv4, so one byte range covers a network of either form.
/// </summary>
internal static class AdminIpBytes
{
    /// <summary>The length of a stored address.</summary>
    public const int Length = 16;

    /// <summary>The value converter of the audit IP column.</summary>
    // EF Core does not pass null to a converter; the nullable types match the nullable column.
    public static readonly ValueConverter<IPAddress?, byte[]?> Converter = new(ip => ip == null ? null : ToBytes(ip), bytes => bytes == null ? null : FromBytes(bytes));

    /// <summary>The 16 bytes of <paramref name="address"/>; IPv4 as <c>::ffff:a.b.c.d</c>.</summary>
    public static byte[] ToBytes(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return (address.AddressFamily == AddressFamily.InterNetwork ? address.MapToIPv6() : address).GetAddressBytes();
    }

    /// <summary>The address of 16 stored bytes; an IPv4-mapped address comes back as IPv4.</summary>
    public static IPAddress FromBytes(byte[] bytes)
    {
        var address = new IPAddress(bytes);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    /// <summary>The first and the last 16-byte address of <paramref name="network"/> (IPv4 in the mapped form).</summary>
    public static (byte[] Low, byte[] High) Range(IPNetwork network)
    {
        var v4 = network.BaseAddress.AddressFamily == AddressFamily.InterNetwork;
        var low = ToBytes(network.BaseAddress);
        var high = (byte[])low.Clone();
        var prefix = network.PrefixLength + (v4 ? AdminAuditIpFilter.MappedPrefix : 0);
        for (var bit = prefix; bit < Length * 8; bit++)
        {
            low[bit / 8] &= (byte)~(0x80 >> (bit % 8));
            high[bit / 8] |= (byte)(0x80 >> (bit % 8));
        }

        return (low, high);
    }

    /// <summary>The audit rows whose address is in <paramref name="network"/>: a byte range on the stored column.</summary>
    public static IQueryable<AdminAuditEntryRow> WhereIn(DbContext context, IQueryable<AdminAuditEntryRow> query, IPNetwork network)
    {
        var (low, high) = Range(network);
        var sql = $"SELECT * FROM {AdminTables.Name<AdminAuditEntryRow>(context)} WHERE {AdminTables.Column<AdminAuditEntryRow>(context, nameof(AdminAuditEntryRow.Ip))} BETWEEN {{0}} AND {{1}}";
        var inRange = context.Set<AdminAuditEntryRow>().FromSqlRaw(sql, low, high);
        return query.Where(e => inRange.Any(r => r.Id == e.Id));
    }
}
