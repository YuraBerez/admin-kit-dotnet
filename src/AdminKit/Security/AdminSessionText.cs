using System.Net;
using System.Net.Sockets;
using AdminKit.Data;

namespace AdminKit.Security;

/// <summary>The two short texts that a session row keeps instead of the raw user agent and IP address.</summary>
internal static class AdminSessionText
{
    public const string UnknownDevice = "Unknown device";

    /// <summary>
    /// A browser and system name such as "Firefox on Windows", from a user agent string; "Unknown
    /// device" when none is known. The raw string is never stored (it can identify a person).
    /// </summary>
    public static string Device(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return UnknownDevice;
        }

        // Order matters: Edge and Opera also say Chrome, Chrome also says Safari.
        var browser = Match(userAgent, ("Edg/", "Edge"), ("OPR/", "Opera"), ("Firefox/", "Firefox"), ("Chrome/", "Chrome"), ("CriOS/", "Chrome"), ("Safari/", "Safari"));
        var system = Match(userAgent, ("Windows", "Windows"), ("Android", "Android"), ("iPhone", "iOS"), ("iPad", "iOS"), ("Mac OS X", "macOS"), ("Macintosh", "macOS"), ("CrOS", "ChromeOS"), ("Linux", "Linux"));
        return (browser, system) switch
        {
            (null, null) => UnknownDevice,
            (null, _) => system!,
            (_, null) => browser,
            _ => $"{browser} on {system}",
        };
    }

    /// <summary>
    /// The address with its host part cleared: IPv4 keeps 3 bytes (<c>203.0.113.0</c>), IPv6 keeps 6
    /// (<c>2001:db8:1::</c>). Enough to tell two places apart, not enough to find a person. Null for no address.
    /// </summary>
    public static string? Ip(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        var keep = address.AddressFamily == AddressFamily.InterNetwork ? 3 : 6;
        Array.Clear(bytes, keep, bytes.Length - keep);
        var text = new IPAddress(bytes).ToString();
        return text.Length <= AdminSession.IpMaxLength ? text : null;
    }

    private static string? Match(string source, params (string Token, string Name)[] names)
    {
        foreach (var (token, name) in names)
        {
            if (source.Contains(token, StringComparison.Ordinal))
            {
                return name;
            }
        }

        return null;
    }
}
