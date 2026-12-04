using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace AdminKit.Security;

/// <summary>
/// The optional host and IP allowlist of the branch (<see cref="AdminKitOptions.RequireHost"/>,
/// <see cref="AdminKitOptions.AllowNetworks"/>). A request that does not match gets 404 before
/// authentication. Only <c>Connection.RemoteIpAddress</c> is read, never a forwarded header.
/// </summary>
internal sealed class AdminAccessFilter
{
    private readonly AdminHostPattern[] _hosts;
    private readonly IPNetwork[] _networks;

    public AdminAccessFilter(IOptions<AdminKitOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;

        // The options validator already refused a value that does not parse.
        _hosts = [.. value.Hosts.Select(h => AdminHostPattern.TryParse(h, out var pattern) ? pattern : throw new InvalidOperationException($"'{h}' is not a host name."))];
        _networks = [.. value.Networks.Select(n => TryParseNetwork(n, out var network) ? network : throw new InvalidOperationException($"'{n}' is not a network."))];
    }

    /// <summary>True when a host or a network rule is set.</summary>
    public bool IsActive => _hosts.Length > 0 || _networks.Length > 0;

    /// <summary>True when the networks of <see cref="AdminKitOptions.AllowNetworks"/> are set.</summary>
    public bool HasNetworks => _networks.Length > 0;

    /// <summary>A network in CIDR notation with no bits set after the prefix.</summary>
    public static bool TryParseNetwork(string? value, out IPNetwork network)
    {
        network = default;
        if (string.IsNullOrWhiteSpace(value) || !value.Contains('/', StringComparison.Ordinal) || !IPNetwork.TryParse(value, out network))
        {
            return false;
        }

        // "10.0.0.1/8" is a typing error (bits set after the prefix), not the network 10.0.0.0/8.
        return IPAddress.TryParse(value[..value.IndexOf('/', StringComparison.Ordinal)], out var address) && address.Equals(network.BaseAddress);
    }

    public bool IsAllowed(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return IsAllowedHost(context.Request) && IsAllowedAddress(context.Connection.RemoteIpAddress);
    }

    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (IsAllowed(context))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private bool IsAllowedHost(HttpRequest request) => _hosts.Length == 0 || _hosts.Any(h => h.Matches(request));

    private bool IsAllowedAddress(IPAddress? address)
    {
        if (_networks.Length == 0)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return _networks.Any(n => n.Contains(address));
    }
}

/// <summary>
/// One host rule, with the port rules of the <c>RequireHost</c> endpoint metadata: <c>name</c>
/// (every port), <c>name:port</c>, <c>name:*</c>, and a leading <c>*.</c> for every subdomain.
/// </summary>
internal readonly record struct AdminHostPattern(string Host, bool Wildcard, int? Port)
{
    public static bool TryParse(string? value, out AdminHostPattern pattern)
    {
        pattern = default;
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        string host;
        string? port = null;
        if (value.StartsWith('['))
        {
            var end = value.IndexOf(']', StringComparison.Ordinal);
            if (end < 0)
            {
                return false;
            }

            host = value[..(end + 1)];
            var rest = value[(end + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':')
                {
                    return false;
                }

                port = rest[1..];
            }

            if (Uri.CheckHostName(host[1..^1]) != UriHostNameType.IPv6)
            {
                return false;
            }
        }
        else
        {
            var colon = value.IndexOf(':', StringComparison.Ordinal);
            if (colon >= 0 && value.IndexOf(':', colon + 1) >= 0)
            {
                return false;
            }

            host = colon < 0 ? value : value[..colon];
            port = colon < 0 ? null : value[(colon + 1)..];
        }

        var wildcard = host.StartsWith("*.", StringComparison.Ordinal);
        var name = wildcard ? host[2..] : host;
        if (!name.StartsWith('[') && Uri.CheckHostName(name) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
        {
            return false;
        }

        int? portNumber = null;
        if (port is not null && port != "*")
        {
            if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535)
            {
                return false;
            }

            portNumber = number;
        }

        pattern = new AdminHostPattern(wildcard ? host[1..] : host, wildcard, portNumber);
        return true;
    }

    public bool Matches(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Host.HasValue)
        {
            return false;
        }

        var name = request.Host.Host;
        var nameMatches = Wildcard
            ? name.Length > Host.Length && name.EndsWith(Host, StringComparison.OrdinalIgnoreCase)
            : string.Equals(name, Host, StringComparison.OrdinalIgnoreCase);
        if (!nameMatches)
        {
            return false;
        }

        if (Port is not { } port)
        {
            return true;
        }

        var requestPort = request.Host.Port ?? (request.IsHttps || string.Equals(request.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return requestPort == port;
    }
}
