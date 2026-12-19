using System.Net.Sockets;
using System.Text;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>Answers LAN discovery queries with this server's address and ports.</summary>
public sealed class LanDiscoveryResponder : IDisposable
{
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _cts = new();
    private readonly int _agentPort;
    private readonly int _webPort;
    private readonly Task _loop;

    public LanDiscoveryResponder(int agentPort, int webPort)
    {
        _udp = new UdpClient(LanDiscovery.Port) { EnableBroadcast = true };
        _agentPort = agentPort;
        _webPort = webPort;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _udp.ReceiveAsync(cancellationToken);
                if (Encoding.UTF8.GetString(result.Buffer) != LanDiscovery.Query)
                {
                    continue;
                }

                var reply = Encoding.UTF8.GetBytes(
                    $"{LanDiscovery.ReplyPrefix} {_agentPort} {_webPort} {Environment.MachineName}");
                await _udp.SendAsync(reply, result.RemoteEndPoint, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Ignore malformed datagrams.
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
        _cts.Dispose();
    }
}
