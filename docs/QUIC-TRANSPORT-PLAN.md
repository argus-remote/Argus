# QUIC transport - technical plan

Status: **not implemented** (architecture project). This document prepares the work.

## Goal

Add an optional QUIC transport for the agent connection:

- 0-RTT reconnection, multiplexed streams, built-in TLS 1.3, connection migration (Wi-Fi to 4G without a reconnect).
- Keeps the existing framed protocol on top of a QUIC stream (one bidirectional stream carries the current frame channel).

## Constraints

- QUIC on Windows is provided by **MsQuic** (`System.Net.Quic` in .NET 8 depends on the MsQuic library, which ships with Windows 11 / recent Windows 10 builds).
- The agent is self-contained: if MsQuic is missing (`QuicListener.IsSupported == false`), fall back to TCP silently.
- The existing TLS/mTLS authentication would move to QUIC's own TLS layer (client certificates are supported through `SslClientAuthenticationOptions`).

## Design

### Server

1. `QuicListener.ListenAsync(new QuicListenerOptions { ListenEndPoint, ApplicationProtocols = [\"argus\"] , ConnectionOptionsCallback = ... })` when `ServerConfig.QuicPort > 0`.
2. Per connection: `AcceptConnectionAsync`, then `AcceptInboundStreamAsync` - the first stream is the frame channel.
3. Certificate pinning is not applicable (QUIC validates the server certificate normally); keep PSK + mTLS for authentication.

### Agent

1. `QuicConnection.ConnectAsync(new QuicClientConnectionOptions { RemoteEndPoint, ClientAuthenticationOptions = { ClientCertificates, TargetHost }, ... })`.
2. Open one bidirectional stream and wrap it in a `Stream` (QuicStream is a Stream) - the `FrameChannel` works unchanged.

### Protocol

No frame change: QUIC is just another stream transport, like WebSocket. `client.json` gains `quicPort` / the host entry gets a `quic://` scheme.

## Risks

- MsQuic may be missing or blocked by the corporate firewall (UDP).
- Connection migration needs the agent to bind to `0.0.0.0`.
- Testing requires a machine where UDP 443 is not filtered.

## Testing plan

1. `QuicListener.IsSupported` guard: the test is skipped when QUIC is unavailable.
2. Loopback connect + Hello + one request/response.
3. Fallback: remove the QUIC port from the config and check TCP is used.

## Estimated effort

- Server listener + agent connect: 1-2 days.
- Config/UI/fallback: 1 day.
- Tests: 1 day.
