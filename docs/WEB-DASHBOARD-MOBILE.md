# Mobile web dashboard (PWA)

The Windows server's web dashboard (`WebDashboard.cs`) serves two interfaces on the
same HTTPS port:

| URL | Interface |
| --- | --- |
| `/` | Desktop dashboard (unchanged) |
| `/mobile/` | Touch-first mobile UI, installable as a PWA |

No native app, no store and no third-party DLL: the phone only needs Safari or Chrome.

## Using it

1. Set a web port and a password/access key in the server settings (`server.json`:
   `webPort` plus `webAccessKeyHash` or `dashboardPasswordHash`).
2. On the phone, open `https://<server>:<webPort>/mobile/` and accept the certificate
   once (it is self-signed unless you use a reverse proxy with a real certificate).
3. Sign in with the dashboard password or web access key. If the dashboard 2FA
   (TOTP) is enabled in the server settings, the page asks for the authenticator
   code as a second step.
4. Install it on the phone (see below). The manifest uses `/mobile/` as its start URL.

## Install on Android and iPhone

The same page is the client for both platforms; there is no APK or IPA to download.

| Platform | Install | Notes |
| --- | --- | --- |
| Android (Chrome, Edge, Samsung Internet) | Menu **Install app** (or the in-app *Install app* button when the browser offers it) | Full PWA: install prompt, Web Push, vibration, orientation lock in fullscreen |
| iPhone / iPad (Safari) | **Share → Add to Home Screen** | Standalone display, PNG home icon; no element fullscreen, no orientation lock, Web Push only from iOS 16.4 |
| Desktop browser | Menu **Install** | Same manifest, desktop dashboard stays at `/` |

The Settings tab detects the platform and shows the matching instructions. Building a
native wrapper (APK/IPA) would additionally require the Android SDK + Java on Windows,
and macOS with Xcode for iOS - neither is required for the PWA path.

The login form also accepts another server URL: entering a different address simply
navigates to `/mobile/` on that server.

The mobile page lives in `windows\src\RemoteAdmin.Server\Resources\mobile.html`
(embedded resource) so it can be edited without touching the C# dashboard code.

## Features

Navigation and shell:

- Bottom navigation: Agents, Alerts, Settings; history-based back button (Android back
  and iOS edge swipe included).
- Dark theme by default, automatic light theme, or manual choice (persisted).
- Onboarding, install button (Android), service-worker update prompt, offline banner,
  cached agent list, safe-area insets, 44 px targets, ARIA labels, reduced-motion support.

Agent list:

- Search, OS filter, All/Online/Favorites chips, sort by name/recent/favorites.
- Favorites and recents persisted locally; long press for open/favorite/copy/share.
- Online counter, update badge when the agent version differs from the server,
  skeleton loading, pull-to-refresh, deep link `?client=NAME`.

Screen view:

- MJPEG stream with monitor, width, quality, FPS and bitrate options.
- Optional H.264 decoding through WebCodecs (Annex B, SPS parsed for the codec
  string, canvas rendering); JPEG remains the default and the fallback.
- Pinch zoom, pan, double-tap, wheel/keyboard zoom, zoom buttons, clamped panning.
- Pause (freezes the last frame), rotation, brightness/contrast, fullscreen with
  landscape lock where supported, Wake Lock while streaming.
- Session timer, resolution, latency colour-coded, bandwidth sparkline, reconnect backoff.
- PNG screenshot with save/share, view-only by default (no input injection).

Actions:

- Message with templates, lock, sleep, log off, restart, shut down, cancel shutdown
  (destructive actions require typing the agent name), disconnect.
- Tools: file browser (download/upload), processes (end), services (start/stop),
  sessions (log off), clipboard (read/write).
- Advanced command console with presets, JSON output, copy/download.
- Agent tag/note/favorite editor (stored server-side), local action journal and
  server audit feed in the Alerts view, stats export.

## New HTTP endpoints

All endpoints below require the `Authorization: Bearer <token>` header from
`POST /api/login` (except the static pages/assets). `{name}` is the agent name.

| Endpoint | Purpose |
| --- | --- |
| `GET /mobile/` | Mobile page |
| `GET /mobile.webmanifest` | Mobile PWA manifest |
| `GET /icon-192.png`, `/icon-512.png`, `/apple-touch-icon.png` | Generated PNG icons |
| `GET /api/client/{name}/stats` | Latency (`sys.ping`) + byte counters per channel |
| `GET /api/client/{name}/screenshot` | One frame, re-encoded as PNG |
| `GET /api/client/{name}/stream.h264` | Raw H.264 frames for WebCodecs: `[length:4][codec][Annex B]` |
| `POST /api/client/{name}/disconnect` | Close the agent connection (audited) |
| `POST /api/logout` | Revoke the current bearer token |
| `GET /api/sessions` | List active web sessions (id, device, address, dates, current) |
| `POST /api/sessions/revoke` | Revoke another session by id |
| `POST /api/sessions/revoke-all` | Revoke every session except the current one |

`GET /api/client/{name}/stream` accepts optional query parameters:
`monitor`, `width` (320-2560), `quality` (20-90), `fps` (1-15) and `maxKbps` (0-50000).
`/screenshot` accepts `monitor`, `width` and `quality`.

The existing `/api/clients` payload gained a `connected` flag and is sorted by name;
`/api/server` now reports `readOnly`.

## Read-only mode and audit

When `RoleContext.ReadOnly` is set, the server refuses write commands
(`message.show`, `power`, …) and the disconnect endpoint returns `403`; the mobile UI
disables those buttons. Screen viewing, screenshots and stats stay available.
Disconnects are written to `audit.log` as `web.disconnect`.

## Security notes

- The password is only sent in a `POST /api/login` JSON body over HTTPS. It is never put
  in a URL and never stored in the page or localStorage; only the session bearer token
  is kept locally.
- The live stream uses a query token because `<img>` cannot send headers. The token is
  short-lived (8 hours) and only valid on the dashboard port.
- The service worker caches only the mobile shell; API calls and streams always go to
  the network.

## Implementation batches

The 500-idea mobile backlog is implemented in small verified batches:

| Batch | Content | Status |
| --- | --- | --- |
| 1 | Embedded mobile page, monitor/quality/FPS/bitrate stream options, stats channels, logout | Done |
| 2 | Remote tools: processes (end), services (start/stop), sessions (log off) | Done |
| 3 | Files: browse, drives, download, upload | Done |
| 4 | Clipboard read/write, agent tag/note/favorite editor, meta on the machine view | Done |
| 5 | Screen recording (MediaRecorder), clip preview, save/share | Done |
| 6 | Chat with the target user (send, transcript polling, close) | Done |
| 7 | Web Push notifications (VAPID, subscriptions, agent online/offline alerts) | Done |
| 8 | 2FA (TOTP) on the web login, for the mobile and desktop pages | Done |
| 9 | Active web sessions: list, revoke one, log out other devices, audit | Done |
| 10 | Files: image preview, text editor, recursive search, delete, copy path | Done |
| 11 | Multi-select agents with bulk message, lock, disconnect and favorite | Done |
| 12 | Agent tags and notes from the server metadata: badges, tag filter, grouped sort | Done |
| 13 | Agent overview: system info, hardware, disk usage meters, monitors | Done |
| 14 | Capture gallery in IndexedDB: reopen, delete, clear, capped at 30 items | Done |
| 15 | Transfers with progress: XHR upload, streamed download, cancel, global panel | Done |
| 16 | Customization: accent colours, density, text size, keyboard shortcuts, last tab | Done |
| 17 | HTTP hardening: CSP, nosniff, frame denial, referrer policy, HSTS, login lockout | Done |
| 18 | GIF recording with an in-page GIF89a + LZW encoder (max 5 s, 320 px wide) | Done |
| 19 | English/French localization (auto or manual), English fallback | Done |
| 20 | H.264 via WebCodecs: raw frame endpoint, Annex B decoder, JPEG fallback | Done |
| 21 | System audio player with volume, codec badge, H.264 FPS counter | Done |
| 22 | Admin tools on mobile: software uninstall, startup removal, task toggle, event log | Done |
| 23 | Command palette: agents, views, actions and commands with recents | Done |
| 24 | Agent list interactions: swipe favorite/actions, collapsible tag groups, ticket badge/editor | Done |
| 25 | Saved servers with quick switch/remove, ephemeral session option on login | Done |
| 26 | File management: new folder, rename, folder actions, delete from the mobile browser | Done |
| 27 | Read-only registry browser: hives, path navigation, value viewer, filter | Done |
| 28 | Screenshot annotation: touch drawing, colours, width, undo, clear, save | Done |
| 29 | System audio recording (MediaRecorder), preview, save/share | Done |
| 30 | Per-agent latency: parallel ping endpoint, coloured badges, latency sort | Done |
| 31 | File hashes (MD5/SHA-1/SHA-256/SHA-512) and binary file comparison | Done |
| 32 | Transfer queue: sequential downloads/uploads, queue label, cancel current and pending | Done |
| 33 | Editor upgrades: file info, line count, reload, save as, unsaved-changes guard | Done |
| 34 | Operator presence badge, unread action counter on Alerts, auto-refresh | Done |
| 35 | Auto quality from latency/bandwidth with cooldown, toggle and feedback | Done |
| 36 | Per-agent history (audit + meta) and event log filters (log, count, errors only) | Done |
| 37 | Process and service detail sheets, scheduled task creation form | Done |
| 38 | Security panel: firewall profiles, RDP toggle, BitLocker, printers | Done |
| 39 | Local user management: list, enable/disable, admin flag, password, create/delete | Done |
| 40 | Drivers and third-party services lists, process suspend/resume | Done |
| 41 | Diagnostics panel: PWA state, storage, caches, permissions, copy/download/clear | Done |
| 42 | Folder manifest creation and integrity verification | Done |
| 43 | App icon badge, manifest shortcuts with ?tab= deep links, settings export/import | Done |
| 44 | Opt-in control mode: user consent prompt, tap/right-click, typed text and special keys | Done |
| 45 | In-page self-tests for the pure helpers, run and export from Diagnostics | Done |
| 46 | Per-server token storage (switch without re-login), screen quality presets | Done |
| 47 | Windows updates list through a dedicated long-timeout endpoint | Done |
| 48 | Remote searches: file contents (grep) and recursive registry search | Done |
| 49 | Battery saver stream caps, battery indicator, network loss auto-stop/resume | Done |
| 50 | Video/GIF capture from the H.264 canvas, installed update history | Done |
| 51 | Audit verification and export, firewall rules list with filter | Done |
| 52 | Screen region capture: drag selection, x/y/w/h stream and screenshot parameters | Done |
| 53 | Clipboard image preview, capture gallery filters and per-entry save/share | Done |
| 54 | File multi-select with bulk download and delete | Done |
| 55 | HTTP parser fuzzing in the integration test (malformed requests keep the dashboard alive) | Done |
| 56 | Disk speed test from the overview (dedicated long-timeout endpoint) | Done |
| 57 | H.264 resilience: keyframe request, decode backpressure, decoder error recovery | Done |
| 58 | Consolidation: desktop link to the mobile view, README section, manual acceptance checklist | Done |
| 59 | Passkeys (WebAuthn ES256): register/list/delete in the PWA, passwordless login, synthetic authenticator test | Done |
| 60 | Full French pass: automatic translation of toasts, confirmations and prompts | Done |
| 61 | Cleanup: battery listener release, backlog status | Done |
| 62 | Operator identity: name at login, shown in sessions and audit entries | Done |
| 63 | Audit of web write commands, uploads, chat and disconnects with the operator name | Done |
| 64 | Passkey login and passkey management on the desktop web page too | Done |
| 65 | Screens wall: sequential live thumbnails for up to 8 agents with cleanup | Done |
| 66 | WSL distributions and shutdown, pagefile configuration | Done |
| 67 | Review fixes: resume from pause, clean stream stop when switching agent | Done |
| 68 | Tools grouped into Remote/System/Session, physical disks panel | Done |
| 69 | Restore point creation, read-only hex preview of remote files | Done |
| 70 | Extended control keyboard: sticky Ctrl/Alt/Shift/Win, navigation and function keys | Done |
| 71 | Background chat watch: unread badge, toast and vibration for remote replies | Done |
| 72 | Final polish: H.264 timestamps follow the effective (battery saver) FPS | Done |
| 73 | Lighthouse audit of both web pages: accessibility and best practices at 100, meta description added | Done |
| 74 | Resumable downloads: HTTP Range on the server (206), automatic retry/resume in the PWA | Done |
| 75 | Audit entry filter/count selector, monitor cycling in the screen view | Done |
| 76 | Launcher PWA: reachability and latency probe per saved server | Done |
| 77 | Lifecycle fixes: timers stopped when leaving the machine view, dynamic labels retranslated | Done |
| 78 | Share target: receive a server URL or text and prefill the login/message fields | Done |
| 79 | Tablet split view: agents list and machine side by side from 900 px | Done |
| 80 | Request body cap (512 MB) with 413 and negative Content-Length rejection | Done |
| 81 | Gzip compression of HTML/JSON/JS/manifest/SVG responses when accepted | Done |
| 82 | Static asset caching (icons/manifests), no-cache service worker, favicon route | Done |
| 83 | HTTP correctness: HEAD support, HTML 404 for browsers, JSON 404 for the API | Done |
| 84 | HTTP keep-alive: multiple requests per TLS connection, pipelining-safe buffer, idle timeout | Done |

Remaining ideas that need more than the current PWA:

- Native widgets, Live Activities and watch complications.
- Real-device (iOS/Android) test automation - the UI is verified in Chromium and
  the server endpoints in the integration test.
- Multi-monitor mosaic - the agent streams one screen at a time per connection.
- Session unlock - the agent exposes logoff/disconnect but no unlock command.

Passkeys are implemented but require HTTPS with a domain name (an IP address is
not a valid WebAuthn RP ID), so they do not work with the default self-signed IP
setup.

## Notifications (Web Push)

Enable them in **Settings → Notifications** on the phone, then allow notifications.
The server keeps their subscription and pushes an alert when an agent connects or
disconnects; tapping it opens the agent. On iPhone, notifications require iOS 16.4+
and the app installed on the home screen.

Server-side, two files live next to the server executable:

| File | Content |
| --- | --- |
| `vapid-keys.json` | VAPID key pair (regenerated only if the file is deleted) |
| `push-subscriptions.json` | Browser subscriptions (`endpoint`, `p256dh`, `auth`) |

The encryption is RFC 8188/8291 (verified against the RFC 8291 test vector in the
integration test) and VAPID is RFC 8292, implemented with .NET crypto only. The
contact subject is `WebPush.Subject` in `WebPush.cs` - change it to your own
`mailto:` address before a public deployment.

## Tests

The integration test's `web dashboard` check covers the mobile page, manifest, PNG
icon, stats, PNG screenshot, query parameters, MJPEG stream and token logout:

```
dotnet run --project windows\tests\RemoteAdmin.IntegrationTest
```

The mobile UI is also smoke-tested in the in-app browser against a mock of the HTTP
endpoints (login, agent list, stream, tools, files, clipboard, theme, navigation).

## Manual acceptance checklist

On a phone (or a responsive emulator), with an agent connected:

- [ ] Login with the password (and the 2FA code when enabled); a wrong password is rejected.
- [ ] Agent list shows name, user, OS, address, version, online dot and admin badge.
- [ ] Search, OS/tag filters, favorites, sort by name/recent/tag/latency.
- [ ] Screen view starts and refreshes; pinch, double-tap and fullscreen work.
- [ ] H.264 selected in the screen settings decodes frames and reports FPS.
- [ ] Region capture streams only the selected area; clearing it restores the full screen.
- [ ] PNG screenshot, GIF, video clip and audio recording appear in Captures.
- [ ] Message, lock, tools (files, processes, services, sessions, registry, security) and chat work.
- [ ] Control mode asks the remote user for consent and only then sends taps and text.
- [ ] Read-only mode disables message, lock, disconnect and control.
- [ ] Notifications: enable, then a test notification is received.
- [ ] Settings: theme, language, export/import, active sessions, diagnostics self-tests.
- [ ] No password appears in the URL or local storage; a non-HTTPS page refuses the login.
