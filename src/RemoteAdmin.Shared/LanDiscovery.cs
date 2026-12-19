using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RemoteAdmin.Shared;

/// <summary>
/// Simple LAN discovery over UDP broadcast: an agent broadcasts a query, a
/// RemoteAdmin server on the same network answers with its address and ports.
/// (mDNS is avoided on purpose: Windows already owns port 5353.)
/// </summary>
public static class LanDiscovery
{
    public const string Query = "ARGUS-DISCOVER";
    public const string ReplyPrefix = "ARGUS-SERVER";

    /// <summary>UDP port used for the discovery exchange (settable for tests).</summary>
    public static int Port { get; set; } = 47777;

    /// <summary>Broadcasts a discovery query and returns the first server that answers.</summary>
    public static async Task<(string Host, int AgentPort, int WebPort)?> DiscoverAsync(TimeSpan timeout)
    {
        using var udp = new UdpClient { EnableBroadcast = true };
        var query = Encoding.UTF8.GetBytes(Query);
        try
        {
            await udp.SendAsync(query, new IPEndPoint(IPAddress.Broadcast, Port));
        }
        catch
        {
            return null;
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            using var receiveTimeout = new CancellationTokenSource(deadline - DateTime.UtcNow);
            UdpReceiveResult result;
            try
            {
                result = await udp.ReceiveAsync(receiveTimeout.Token);
            }
            catch
            {
                break;
            }

            var text = Encoding.UTF8.GetString(result.Buffer);
            if (!text.StartsWith(ReplyPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var parts = text.Split(' ');
            if (parts.Length >= 3
                && int.TryParse(parts[1], out var agentPort)
                && int.TryParse(parts[2], out var webPort)
                && agentPort is > 0 and <= 65535
                && webPort is >= 0 and <= 65535)
            {
                return (result.RemoteEndPoint.Address.ToString(), agentPort, webPort);
            }
        }

        return null;
    }
}
