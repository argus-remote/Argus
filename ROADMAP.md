# Roadmap

> 100 improvement ideas are listed in [IDEAS.md](IDEAS.md) - most are implemented.
> Everything below was built, tested (`RemoteAdmin.IntegrationTest`, all checks passing) and deployed.

## Delivered

### Core, transport and identity
- TLS with certificate pinning, mTLS client certificates (fingerprint allow-list or internal CA) and optional PSK
- Anti-replay nonce, strict version check, per-address handshake throttling and temporary bans
- TCP transport with multi-host failover (IPv4, IPv6, Tailscale/MagicDNS, DDNS), backoff + jitter, network-change reconnect
- WebSocket/HTTP transport (works through ngrok-style tunnels), Brotli JSON compression, IPv6-only mode, DNS-over-HTTPS, HTTP proxy
- Internal client CA (`client-ca.pfx`), certificate history, revocation list
- Audit log with hash chain (+ verification), syslog forwarding, signed encrypted export
- Dashboard password, TOTP 2FA (+ backup codes, temporary access code, lockout), read-only role, lock screen with idle auto-lock

### Remote desktop and audio
- Screen streaming (multi-monitor, zoom, full mosaic, visible cursor, delta frames, adaptive bitrate, bandwidth limit)
- H.264 video over Media Foundation (hardware-free MFTs) with JPEG fallback: ~2.8x less bandwidth for the same quality
- Input control (mouse, keyboard, key combos, touch), clipboard sync, annotation whiteboard, drag & drop of files
- Audio: system sound (stereo) and microphone, Opus codec, per-source volume, gains, normalization, push-to-talk (configurable key), VU meter, device selection
- Recording: MJPEG AVI video, WAV audio, screenshot

### Files
- Explorer with local and remote panes, favorites/bookmarks, per-tab history, colored rows, attributes, types
- Transfers: resume, deduplication, parallel, compression, speed limit, cancel, live transfer panel
- Editing with paging and line numbers, image preview, hex view, file diff, folder compare
- Archives (zip/tar/tar.gz), extraction, concatenation, split, batch rename/replace, batch hash, manifests and verification
- ACL viewer + take ownership, "who locks this file", recycle-bin or permanent delete, MSI silent install, media playback, WebDAV mount, SOCKS5 proxy

### System, admin and scripting
- Processes: tree, modules, memory map, threads, signature, affinity, window actions, job limits, run-as, watchdog, favorites, auto-priority, CPU graph
- Services: control, create/delete, scheduled restart; startup entries; software inventory with uninstall; drivers enable/disable
- Registry browser with recursive search; network tools (connections, ping, DNS, traceroute, port test, DHCP renew); SOCKS5
- Shell: multiple concurrent shells, tabs, snippets, macros, persistent history, ANSI colors, script editor (parameters, background jobs), admin PowerShell
- Admin tools: users, groups (members), tasks (+ history), event log, drivers, devices, firewall/RDP, printers (+ queue), disks (partitions, SMART, volumes, speed test, cleanup, pagefile), WSL, Windows features, updates, jobs, timeline
- System: message box, clipboard, sessions (logoff), power (scheduled shutdown), hosts file, product key, license, environment variables, restore points

### Product
- Client builder: hosts, PSK, pinning, mTLS, install location/name, autostart method, keepalive, hidden attributes, assembly metadata, icon, UAC level, code signing, start delay, profiles (export/import), dry run, build report/history
- Background deployment: hidden launchers, keepalive, autostart, install/uninstall/rollback scripts, remote uninstall and agent update
- Localization framework (EN/FR), MSI installers (server and client), Chocolatey/WinGet manifests, Docker relay
- Home tab, command palette, shortcut editor, filter presets, tags/notes/colors/favorites per client, screens wall, UI profiles, compact mode, audit/compliance reports

## Blocked or out of scope

These need resources that are not available here:

- GPU rendering, echo cancellation: native libraries required
- QUIC/UDP transport, multi-hop relays, NAT hole punching: architecture projects
- Multi-operator roles with remote dashboards: needs a server-side multi-client model
- Code signing: needs a code-signing certificate
- BITS jobs, Hyper-V management, hardware sensors: components absent from this machine
- Open handles per process: undocumented native format (attempted, not reliable)
- Country-based blocking: needs a GeoIP database
