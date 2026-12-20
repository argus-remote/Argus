<p align="center">
  <img src="assets/argus-logo.png" alt="Argus logo" width="140" />
</p>

<h1 align="center">Argus</h1>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white" alt=".NET 8" />
  <img src="https://img.shields.io/badge/C%23-12-239120?logo=csharp&logoColor=white" alt="C# 12" />
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white" alt="Windows" />
  <img src="https://img.shields.io/badge/TLS-1.2%20%7C%201.3-2E7D32?logo=letsencrypt&logoColor=white" alt="TLS" />
  <img src="https://img.shields.io/badge/auth-mTLS%20%2B%20PSK-8A2BE2" alt="mTLS + PSK" />
  <img src="https://img.shields.io/badge/version-2.0.0-blue" alt="Version" />
  <img src="https://img.shields.io/badge/self--hosted-yes-success" alt="Self-hosted" />
  <img src="https://img.shields.io/badge/status-active-brightgreen" alt="Status" />
</p>

<!-- Une fois publié sur GitHub, tu peux ajouter :
[![Downloads](https://img.shields.io/github/downloads/OWNER/ARGUS/total.svg)](https://github.com/OWNER/ARGUS/releases)
[![Stars](https://img.shields.io/github/stars/OWNER/ARGUS.svg)](https://github.com/OWNER/ARGUS)
-->

**Self-hosted remote administration for Windows - encrypted end to end.**

Argus is a remote administration suite written in C# (.NET 8). It pairs a WinForms
dashboard with a lightweight agent: the dashboard listens for agents and opens one
management tab per connected machine. The agent dials out to the server, so it works
behind NAT, CGNAT or a public IPv4/IPv6 without opening anything on the target network.

Every exchange travels over a single TLS 1.2/1.3 connection with certificate pinning,
per-machine client certificates (mTLS) and an optional pre-shared key.

> **Use at your own risk.** Argus is an administration tool for machines you own or
> are authorized to manage. The author accepts **no responsibility** for any misuse,
> unauthorized access, surveillance or damage caused by this software or by third
> parties using it.

## Screenshots

<!-- Ajoute tes captures dans docs/screenshots/ puis décommente :
![dashboard](docs/screenshots/dashboard.png)
![remote-desktop](docs/screenshots/desktop.png)
![files](docs/screenshots/files.png)
-->

_The dashboard, remote desktop, file manager and admin tools - screenshots coming soon._

## Features

* TCP transport with automatic failover across several server addresses (IPv4, IPv6, Tailscale, DNS name), backoff + jitter, WebSocket/HTTP transport, HTTP proxy, DNS-over-HTTPS
* Encrypted communication (TLS 1.2/1.3, pinned server certificate, mTLS client certificates with allow-list or internal CA, optional PSK, TOTP 2FA on the dashboard)
* Remote desktop: multi-monitor, quality/FPS/width, fit/100 %/stretch, zoom, view-only mode, key combos, screenshots, delta frames, adaptive bitrate, touch input, annotation, session recording (AVI)
* Audio streaming: target system sound (stereo, WASAPI loopback) and microphone, Opus codec, per-source volume/gain, equalizer, noise gate, push-to-talk, VU meter, device selection
* File manager: browse (local + remote panes), download (files or folder as ZIP), upload (resume, deduplication, compression, speed limit), rename, copy, search, hash (SHA-256/MD5/SHA-1/SHA-512), edit text, hex view, diff, folder compare, manifests, archives, delete (recycle bin), recursive folder sizes, play media on the target, WebDAV mount, ACL
* Process manager: CPU %, memory, company, path, priority, suspend/resume, end process or tree, modules, memory map, threads, signature, owner, affinity, window actions, job limits, watchdog, CPU history
* Services, drivers, devices, startup entries, software inventory with uninstall, network tools (connections, ping, DNS, port test, traceroute, DHCP renew), SOCKS5 proxy
* Interactive shells (several at once, `cmd.exe` or PowerShell), script editor, registry editor with search, clipboard, sessions, power actions
* Admin tools (elevated agents): local users and groups, scheduled tasks, event log, drivers, firewall, RDP, printers, disks (partitions, SMART, volumes, speed test), pagefile, restore points, WSL, Windows features, updates, background jobs, timeline, PowerShell console
* Client builder: hosts, PSK, pinning, mTLS, install location, autostart method, keepalive, hidden attributes, assembly metadata, icon, UAC level, code signing, start delay, profiles, dry run, build reports
* Background deployment: hidden launchers, keepalive, autostart, install/uninstall/rollback scripts, remote uninstall and agent update from the dashboard
* Audit log with hash chain, compliance reports, read-only role, per-client tags/notes/colors/favorites, command palette, screens wall, localization (EN/FR), MSI installers, Chocolatey/WinGet manifests
* Mobile web dashboard (PWA) served by the web dashboard at `/mobile/`: installable on Android and iPhone, agent list with tags/notes/latency, MJPEG and H.264 (WebCodecs) screen view with pinch zoom and region capture, PNG/GIF/video/audio captures, chat, files, processes, services, sessions, registry, security panels, Web Push notifications, TOTP 2FA, session management; optional native Android/iOS shells in `mobile/` (see `docs\WEB-DASHBOARD-MOBILE.md`)

## How it works

```
                 TLS 1.2/1.3 (pinned cert + mTLS + PSK)
  RemoteAdmin.Client.exe  ───────────────────────────────▶  RemoteAdmin.Server.exe
  (agent: console/tray)                                      (dashboard: WinForms)
        │                                                          │
        └── executes dashboard commands                          └── one tab per machine
```

The agent needs no inbound port: it connects out to the server. Binary streams
(screen JPEG, audio PCM, file transfers) use separate channels on the same connection.

## Download

* [Latest release](https://github.com/OWNER/ARGUS/releases) (dashboard + agent package)
* The agent package (`RemoteAdmin-Client`) is ready to deploy: copy it to the target and
  double-click `install-client.vbs`.

## Supported runtimes and operating systems

* .NET 8 SDK to build; the agent is published **self-contained** (no .NET needed on the target)
* Windows 10 and Windows 11 (x64)

## Compiling

```powershell
dotnet build RemoteAdmin.sln -c Release
```

The outputs end up in:

* `src\RemoteAdmin.Server\bin\Release\net8.0-windows\RemoteAdmin.Server.exe`
* `src\RemoteAdmin.Client\bin\Release\net8.0-windows\RemoteAdmin.Client.exe`

Single-file agent:

```powershell
dotnet publish src\RemoteAdmin.Client -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## Building a client

| Mode | Usage | Description |
| --- | --- | --- |
| Debug configuration | Testing | Runs the agent directly with `client.json` next to the executable. |
| Release configuration | Production | Start `RemoteAdmin.Server.exe` and use **Build client…** in the dashboard. |

The builder generates: `client.json`, `client.pfx` (mTLS identity), hidden launchers,
`keepalive.vbs`, autostart scripts and `install-client.vbs` / `uninstall-client.vbs`.
Its settings are remembered in `client-builder.json`.

## Complete tutorial

### 1. Requirements

- Windows 10/11 (x64).
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build the server and the agent.
- Nothing on the target machine: the agent is published self-contained.

### 2. Build

```powershell
dotnet build RemoteAdmin.sln -c Release
```

The dashboard is `src\RemoteAdmin.Server\bin\Release\net8.0-windows\RemoteAdmin.Server.exe`.

### 3. First start of the server

1. Run `RemoteAdmin.Server.exe`.
2. Choose the listening port (`4444` by default) and press **Start**.
3. On first launch a `server.pfx` certificate is created next to the executable.
4. Open **⚙ Settings…**:
   - note the **certificate fingerprint** (it is pre-filled in the builder),
   - press **Generate** for the **PSK** and save - the agent will have to present it,
   - optionally enable "start with Windows" for the dashboard.
5. Optional - desktop shortcut: run `Creer-raccourci-serveur.bat`
   (repository root, for example `C:\Users\Miran\Documents\Argus-Update\Creer-raccourci-serveur.bat`)
   to put a **Serveur RemoteAdmin** shortcut on your Desktop. It works on any PC: the script
   looks for `RemoteAdmin.Server.exe` next to it, or in the Release/Debug build folders of the repo.

### 4. Build the agent package

Press **🛠 Build client…** and walk through the pages:

| Page | What to set |
| --- | --- |
| **Identification** | Client tag shown in the dashboard (machine name by default), optional single-instance mutex. |
| **Connection** | One or more server addresses (`host:port`, IPv6 in brackets) - they are tried in order. Fingerprint and PSK are pre-filled from the server settings. Reconnect delay. |
| **Publication** | Output folder, mode (*publish* self-contained / *copy existing build* / *config only*), single file, ZIP, visible launcher, run after build, autostart scripts, keepalive. |
| **Installation** | Install location (LocalAppData by default; Program Files/System require UAC), subdirectory, executable name, hidden attributes, startup shortcut name, assembly metadata (product, company, version, icon). |
| **Summary** | Review the generated `client.json` and the plan, then **Build client**. |

The output folder contains:

```
RemoteAdmin.Client.exe    the agent (self-contained)
client.json               hosts, reconnect delay, PSK, pinned fingerprint
client.pfx                unique mTLS identity of this deployment
start-client.vbs          visible console (debugging)
start-client-hidden.vbs   background, no window
keepalive.vbs             restarts the agent if it stops (checks every minute)
install-client.vbs        copies to %LOCALAPPDATA%, adds autostart, launches
uninstall-client.vbs      stops everything and removes the installation
```

> `client.pfx` is the machine identity: build one package per machine group, do not reuse the same package everywhere.

### 5. Deploy on the target machine

1. Copy the whole folder to the target.
2. Double-click **`install-client.vbs`**.
   - No administrator rights needed for the default LocalAppData location.
   - Run it **as administrator** to get an elevated agent (unlocks the Admin tab actions).
3. The agent starts hidden and the machine appears in the dashboard.

Manual start (without installing): `wscript start-client-hidden.vbs`, or `wscript keepalive.vbs` to get the automatic restart.

To remove it: `uninstall-client.vbs` on the target, or **Uninstall…** from the dashboard while connected.

### 6. Reach the server from anywhere

The agent connects *out* to the server, so only the server side has to be reachable. Put several addresses in `client.json` - the agent tries them in order:

```json
"hosts": [
  "mybox.example.net:54444",
  "my-pc.tail42.ts.net:4444",
  "[2001:db8::1234]:4444"
]
```

(DDNS name following your public IP, Tailscale/MagicDNS name, direct IPv6 - in the order you want them tried.)

- **Port forwarding** (nothing to install on the target): forward TCP 4444 (or any port) on the box to the server machine, and use a DDNS name. Best permanent option when you have a public IPv4.
- **Tailscale** (install on both machines): each machine joins your tailnet and uses its `*.ts.net` name - works behind CGNAT and on any network.
- **IPv6**: works if both ends have IPv6 and the box lets the port in.
- **Relay** (VPS): run a relay such as rathole on a small server so the agent connects without touching your box.

### 7. Using the dashboard

Select a machine and press **Open** (or double-click) to get its tab:

| Tab | Use |
| --- | --- |
| **Desktop** | Screen stream and control. **🔊 PC sound** and **🎤 Microphone** listen to the target while streaming. |
| **Files** | Browse, upload/download, edit, search, hash, delete, recursive folder sizes, **▶ Play** media on the target. |
| **Processes** | List with CPU/memory, priority, suspend/resume, kill tree. |
| **Services** | Start/stop/restart, startup type, details. |
| **Startup / Software** | Autostart entries and installed programs. |
| **Shell** | Interactive `cmd.exe` or PowerShell session. |
| **Registry** | Browse and edit hives and values. |
| **Network** | Connections, ping, DNS, port test, traceroute. |
| **System** | Hardware, environment, sessions, clipboard, message box, lock/logoff/reboot. |
| **Admin** | Users, scheduled tasks, event log and an admin PowerShell - write actions require an elevated agent. |

### 8. Security checklist

- [ ] A strong PSK is set on the server **and** in `client.json`.
- [ ] Each deployment has its own `client.pfx` (mTLS allow-list in `server.json`).
- [ ] `server.pfx` is backed up: regenerating it breaks every existing agent.
- [ ] The listening port is only open when you need it, and never without a PSK.
- [ ] You only manage machines you own or are authorized to administer.

### 9. Update

1. Stop the agent (`keepalive` + client) on the target, or use the dashboard.
2. Replace the files (or rebuild a package from the new dashboard).
3. Run `install-client.vbs` again - it overwrites the installation and restarts the agent.

### 10. Troubleshooting

| Symptom | Cause / fix |
| --- | --- |
| `No connection could be made because the target machine actively refused it` | Server not started, wrong port, or port not forwarded. |
| `The server certificate fingerprint does not match` | `server.pfx` was regenerated: rebuild the agent config with the new fingerprint. |
| `Authentication failed` | PSK mismatch between server and `client.json`. |
| Agent not listed | Run `start-client.vbs` on the target to see its console, check the hosts list. |
| Admin actions greyed out | The agent is not elevated: reinstall it as administrator. |
| No audio | WASAPI only delivers data while something plays on the target; the microphone needs a capture device. |

### 11. Agent command line

```
RemoteAdmin.Client.exe [--server host:port] [--fingerprint HEX]
                       [--psk KEY] [--name TAG] [--mutex NAME]
                       [--reconnect-delay MS] [--client-cert PATH]
                       [--detach]
```

Values not passed on the command line come from `client.json` next to the executable.

## Security

* TLS 1.2/1.3 with certificate pinning on the agent side
* Per-machine client certificates (mTLS) with an allow-list in `server.json`
* Optional pre-shared key as a second factor
* Only the agent listener is exposed; the dashboard never listens on the network

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) - issues and pull requests are welcome.

## Roadmap

See [ROADMAP.md](ROADMAP.md).

## Documentation

The dashboard is self-explanatory; the deployment package ships a `LISEZMOI.txt`
with the install/autostart/keepalive options, and the `rathole-relay` folder next to
it contains `TUTORIEL.md` for the optional relay setup.

## Disclaimer

Argus is provided **as is**, without any warranty, express or implied. It is intended
for administering **your own machines** or machines you have explicit authorization to
manage.

**The author accepts no responsibility or liability** for:

- any misuse, including unauthorized access, surveillance or data theft;
- any damage, data loss or service interruption caused by this software;
- the way third parties use the binaries or the source code.

Deploying Argus on someone else's machine, or monitoring people without their
knowledge and consent, is illegal in most countries. You are solely responsible for
how you use and distribute it.

## License

No license file is provided yet - all rights reserved by the author until a
license is chosen.

## Thank you!

Feedback, bug reports and contributions are welcome.

---

`windows` `remote-administration` `csharp` `dotnet` `winforms` `tls` `mtls`
`remote-desktop` `file-transfer` `registry` `powershell` `admin-tools`
`self-hosted` `nat-traversal` `audio-streaming` `security`
