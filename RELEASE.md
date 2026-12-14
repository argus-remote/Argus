# Argus v2.0.0

**First public release of the self-hosted remote administration suite for Windows.**

## Changelog

- TLS 1.2/1.3 transport with pinned server certificate, per-machine client certificates (mTLS) and optional pre-shared key (PSK)
- Multi-host failover: IPv4, IPv6, Tailscale/MagicDNS and DDNS names, tried in order
- Remote desktop: multi-monitor, quality/FPS/width, fit/100 %/stretch, view-only mode, key combos, screenshots
- Audio streaming: target system sound (WASAPI loopback) and microphone, 16 kHz mono PCM
- File manager: browse, download (files or folders as ZIP), upload, rename, copy, search, SHA-256, edit text, delete, recursive folder sizes, play media on the target
- Process manager, services, startup entries, software inventory, network tools
- Interactive shell (`cmd.exe` / PowerShell), registry editor, clipboard, sessions, power actions
- Admin tools for elevated agents: local users, scheduled tasks, event log and an admin PowerShell console
- Client builder: hosts, PSK, pinning, mTLS, install location, autostart, keepalive, hidden attributes, assembly metadata and icon; settings are remembered
- Background deployment: hidden launchers, keepalive, autostart, install/uninstall scripts and remote uninstall from the dashboard
- Tray icon while the dashboard is minimized

## Notes

- Deploy the **same version** of the server and the agent together.
- The agent package (`Argus.Client-2.0.0.zip`) contains a `client.pfx` identity: build a fresh package from the dashboard for each machine group instead of reusing it everywhere.
- Configure a **PSK** before exposing the listener, and keep `server.pfx` safe - the agent pins its fingerprint.
- Updating is recommended.

## Disclaimer

Provided **as is**, without warranty. Use it only on machines you own or are
authorized to manage. **The author accepts no responsibility** for misuse,
unauthorized access, surveillance, damage or data loss caused by this software
or by third parties using it. You are solely responsible for your deployment.

## Assets

| Asset | SHA-256 |
|---|---|
| `Argus.Server-2.0.0.zip` (dashboard) | `<SHA-256 a generer>` |
| `Argus.Client-2.0.0.zip` (agent package) | `<SHA-256 a generer>` |

## Quick start

1. Unzip `Argus.Server-2.0.0.zip`, run `RemoteAdmin.Server.exe`, press **Start**.
2. On the target machine, unzip `Argus.Client-2.0.0.zip` and double-click `install-client.vbs`.
3. The machine appears in the dashboard.

> Use Argus only on machines you own or are responsible for.
