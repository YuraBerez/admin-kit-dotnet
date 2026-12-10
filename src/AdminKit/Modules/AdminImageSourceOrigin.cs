using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace AdminKit.Modules;

/// <summary>
/// Checks an image source of a module before it goes into the CSP <c>img-src</c> directive. It
/// accepts an origin only (<c>scheme://host[:port]</c>), so a value cannot add a directive, a
/// wildcard or a path.
/// </summary>
internal static class AdminImageSourceOrigin
{
    /// <summary>Returns the origin in lower case, or throws <see cref="ArgumentException"/>.</summary>
    public static string Normalize(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (!TryNormalize(origin, out var normalized))
        {
            throw new ArgumentException(
                "An image source must be an origin: https://host[:port] (http only for a loopback host), with no path, query, user information, wildcard, quote, semicolon, comma or space.",
                nameof(origin));
        }

        return normalized;
    }

    private static bool TryNormalize(string origin, out string normalized)
    {
        normalized = string.Empty;
        var separator = origin.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0)
        {
            return false;
        }

        var scheme = origin[..separator].ToLowerInvariant();
        var authority = origin[(separator + 3)..];
        if (scheme is not ("https" or "http") || authority.Length == 0 || authority.Length > 253)
        {
            return false;
        }

        if (!TrySplitAuthority(authority, out var host, out var port))
        {
            return false;
        }

        var loopback = IsLoopbackHost(host);
        if (scheme == "http" && !loopback)
        {
            return false;
        }

        normalized = port is null ? $"{scheme}://{host}" : $"{scheme}://{host}:{port}";
        return true;
    }

    // The exact name localhost, or an IP address that is a loopback address. A name that only
    // starts with 127. (for example 127.evil.example) is a normal host name.
    private static bool IsLoopbackHost(string host)
    {
        if (host == "localhost")
        {
            return true;
        }

        var literal = host.StartsWith('[') ? host[1..^1] : host;
        return IPAddress.TryParse(literal, out var address) && IPAddress.IsLoopback(address);
    }

    private static bool TrySplitAuthority(string authority, out string host, out string? port)
    {
        host = string.Empty;
        port = null;
        string hostPart;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                return false;
            }

            hostPart = authority[..(close + 1)];
            var rest = authority[(close + 1)..];
            if (!IPAddress.TryParse(hostPart[1..^1], out var address) || address.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            if (rest.Length > 0 && !TryPort(rest, out port))
            {
                return false;
            }
        }
        else
        {
            var colon = authority.IndexOf(':', StringComparison.Ordinal);
            hostPart = colon < 0 ? authority : authority[..colon];
            if (colon >= 0 && !TryPort(authority[colon..], out port))
            {
                return false;
            }

            if (!IsHostName(hostPart))
            {
                return false;
            }
        }

        host = hostPart.ToLowerInvariant();
        return true;
    }

    private static bool TryPort(string text, out string? port)
    {
        port = null;
        if (text.Length < 2 || text[0] != ':' || !int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535)
        {
            return false;
        }

        port = number.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsHostName(string host)
    {
        if (host.Length == 0 || host[0] is '.' or '-' || host[^1] is '.' or '-')
        {
            return false;
        }

        foreach (var c in host)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            {
                return false;
            }
        }

        return !host.Contains("..", StringComparison.Ordinal);
    }
}
