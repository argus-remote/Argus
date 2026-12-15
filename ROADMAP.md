# Roadmap

> 100 improvement ideas are listed in [IDEAS.md](IDEAS.md); 89 are implemented.

## Done

### Core and transport
- TLS with certificate pinning, mTLS client certificates (allow-list or internal CA) and optional PSK
- Anti-replay nonce, strict version check, per-address handshake throttling
- TCP transport with multi-host failover (IPv4, IPv6, Tailscale/MagicDNS, DDNS) and backoff + jitter
- WebSocket/HTTP transport (works through ngrok-style tunnels)
- Internal client certificate authority (`client-ca.pfx`)
- Brotli compression of JSON frames, IPv6-only mode

### Desktop and audio
- Remote desktop with input control, multi-monitor, fit/100 %/stretch, key combos, screenshots
- Visible cursor, active-monitor detection, delta frame updates, bandwidth limit
- System audio (WASAPI loopback) and microphone, Opus codec, volume control, push-to-talk
- Session recording (MJPEG AVI), clipboard sync, touch input, drag & drop files

### Files
- Browse, download (file or folder ZIP), upload with resume + deduplication, parallel transfers
- Rename, copy, search, SHA-256, text editing with paging, delete (recycle bin or permanent)
- Recursive folder sizes, ZIP extraction, image preview, ACL viewer + take ownership
- "Who locks this file" (Restart Manager), media playback on the target, folder sync

### Administration
- Processes: list, tree, priority, suspend/resume, kill tree, modules, memory map, job limits
- Services: start/stop/restart, startup type, details, create/delete, scheduled restart
- Startup entries, software inventory, network tools, registry editor, interactive shell
- Users, scheduled tasks, event log, groups, drivers, firewall, RDP, printers, disks, WSL
- Admin PowerShell, background jobs, run as another user, Windows Update search, SOCKS5 proxy

### Deployment and product
- Client builder: hosts, PSK, pinning, mTLS, install location, autostart, keepalive, hidden attributes,
  assembly metadata, icon, execution level, code signing, profiles
- Background deployment (hidden launchers, keepalive, autostart), install/uninstall/rollback scripts
- Remote uninstall and agent self-update from the dashboard
- Audit log with hash chain, dashboard password, read-only role, per-client tags/notes/colors,
  command palette, filter presets, persistent shell history, snippets, activity log export
- Multilingual UI framework (English/French), MSI installer, Chocolatey/WinGet manifests, Docker relay

## Blocked or major projects

These need resources that are not available in the current environment:

- UDP and QUIC transports (multi-hop relays, NAT hole punching): architecture project
- H.264/VP9 video, GPU rendering, echo cancellation: require native libraries
- Hardware sensors, Hyper-V management: require specific hardware/roles
- BITS jobs: COM interface unavailable on the build machine
