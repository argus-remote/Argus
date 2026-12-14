namespace RemoteAdmin.Shared;

/// <summary>Parses and formats "host", "host:port", "[ipv6]" and "[ipv6]:port" endpoint strings.</summary>
public static class EndpointParser
{
    public const int DefaultPort = 4444;

    public static bool TryParse(string value, out string host, out int port)
    {
        host = "";
        port = DefaultPort;
        value = value.Trim();
        if (value.Length == 0)
        {
            return false;
        }

        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0)
            {
                return false;
            }

            host = value[1..close];
            if (close + 2 < value.Length
                && value[close + 1] == ':'
                && int.TryParse(value[(close + 2)..], out var bracketedPort))
            {
                port = bracketedPort;
            }

            return true;
        }

        var separator = value.LastIndexOf(':');
        if (separator > 0
            && value.IndexOf(':') == separator
            && int.TryParse(value[(separator + 1)..], out var singlePort))
        {
            host = value[..separator];
            port = singlePort;
            return true;
        }

        host = value;
        return true;
    }

    public static string Format(string host, int port)
    {
        host = host.Trim();
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']');
            if (close > 0 && close + 1 < host.Length && host[close + 1] == ':')
            {
                return host;
            }

            return $"[{(close > 0 ? host[1..close] : host)}]:{port}";
        }

        return host.Count(character => character == ':') > 1
            ? $"[{host}]:{port}"
            : $"{host}:{port}";
    }
}
