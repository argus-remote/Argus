using System.Net;

namespace RemoteAdmin.Server;

// Optional CIDR allow-list for incoming agent connections (empty = allow everyone).
public static class NetworkAllowList
{
    public static bool IsAllowed(IPAddress? address, IReadOnlyList<string> networks)
    {
        if (networks.Count == 0)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        var mapped = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        foreach (var network in networks)
        {
            if (string.IsNullOrWhiteSpace(network))
            {
                continue;
            }

            if (network.Contains('/'))
            {
                if (IPNetwork.TryParse(network.Trim(), out var cidr) && cidr.Contains(mapped))
                {
                    return true;
                }
            }
            else if (IPAddress.TryParse(network.Trim(), out var single) && single.Equals(mapped))
            {
                return true;
            }
        }

        return false;
    }
}
