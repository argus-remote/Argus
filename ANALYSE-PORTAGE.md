# Analyse et portage d'Argus vers Linux et mobile

Ce document analyse l'édition Windows (`windows/`) et décrit ce qui a été porté dans
`linux/` et `mobile/`. Le dossier `windows/` n'a pas été modifié.

## 1. Architecture de l'édition Windows

```
RemoteAdmin.Client.exe  ──TLS 1.2/1.3 (pin + mTLS + PSK)──▶  RemoteAdmin.Server.exe
(agent console/tray, WinForms)                                (dashboard WinForms)
        │                                                             │
        └── exécute les commandes du dashboard                        └── un onglet par machine
```

Trois projets (.NET 8, C# 12, ~22 000 lignes sans les ressources) :

| Projet | Rôle | Lignes |
| --- | --- | --- |
| `RemoteAdmin.Shared` | Protocole binaire/JSON, DTO, certificats, WebSocket, Media Foundation (H.264) | ~1 100 |
| `RemoteAdmin.Client` | Agent : capture d'écran, audio, fichiers, processus, services, shell, registre, admin | ~5 700 |
| `RemoteAdmin.Server` | Dashboard WinForms : onglets par machine, builder de client, dialogue de réglages | ~16 000 |

Points clés du protocole (réutilisables tels quels) :

- trames binaires : en-tête 5 octets (longueur big-endian + type JSON / JSON brotli / binaire),
  canal de 4 octets pour les flux binaires (écran = 1, audio = 2/3, transferts ≥ 100) ;
- enveloppe JSON `Message { id, kind, command, payload }` avec `kind` = request / response / error / event ;
- TLS mutuel : certificat serveur épinglé (SHA-256), certificats clients mTLS optionnels,
  PSK facultative, nonce anti-replay ;
- l'agent se connecte en sortie au serveur : aucun port entrant sur la machine cible.

## 2. Ce qui est spécifique à Windows

| Dépendance | Utilisée par | Équivalent Linux retenu |
| --- | --- | --- |
| WinForms (UI) | dashboard, agent (boîtes de dialogue, curseur) | dashboard web (ASP.NET Core + HTML/JS), agent console |
| Registre | agent (reg.*), admin, info matériel | non disponible → erreur explicite (les fichiers de config remplacent) |
| WMI / System.Management | processus (owner), disques, matériel | `/proc`, `lsblk`, `lspci`, `smartctl` |
| Service Control Manager | services, démarrage | `systemctl` / `launchctl` (macOS) |
| WASAPI / NAudio | audio | `parec` (PulseAudio/PipeWire), PCM brut |
| Media Foundation (H.264) | écran | capture JPEG via `import`/`grim`/`ffmpeg`/`scrot`, flux JPEG |
| DPAPI | protection de la PSK | permissions de fichier 600 + variable `ARGUS_PSK` |
| VBS / MSI / Chocolatey | installation | systemd + scripts `install-*.sh` |
| WTS / sessions | sessions | `loginctl` ou `who` |

## 3. Stratégie du portage

1. **Réutiliser le cœur portable** : `Protocol.cs`, `Dtos.cs`, `Certificates.cs`,
   `EndpointParser.cs`, `SocketTuning.cs`, `WebSocketStream.cs`, `AgentConnection.cs`,
   `AuditLog.cs`, `Totp.cs` ont été copiés sans modification fonctionnelle dans `linux/`.
2. **Réécrire la couche plateforme de l'agent** : chaque fichier Windows a son équivalent
   Linux (`ServiceManager` → systemd, `ProcessTools` → `/proc`, `ScreenStreamer` → outils
   de capture standard, `InputSender` → `xdotool`/`ydotool`, etc.).
3. **Remplacer l'UI WinForms par un dashboard web** : le serveur Linux est headless et
   sert une interface responsive (ordinateur, téléphone, PWA installable). C'est aussi
   la « version mobile » : un téléphone ne peut pas héberger d'agent, il pilote.
4. **Support macOS best-effort** : même code source, avec des branches natives
   (`pbcopy`, `screencapture`, `launchctl`, `brew`, `ps`, `open`, `pmset`).

## 4. Fonctionnalités portées

| Domaine | Linux | macOS (best effort) |
| --- | --- | --- |
| Connexion agent (TLS, pin, mTLS, PSK, proxy, DoH, WebSocket) | ✅ | ✅ |
| Fichiers (liste, lecture, écriture, hash, recherche, grep, zip, upload/téléchargement, manifest, split/concat, ACL via getfacl) | ✅ | ✅ (ACL/attributs Unix) |
| Processus (liste CPU/RAM, kill arbre, priorité, suspend/resume, threads, maps, modules, owner, affinity) | ✅ | liste/kill/priorité ; détails → message clair |
| Shell interactif | ✅ bash/sh/zsh/pwsh/python | ✅ |
| Services | ✅ systemd | launchctl (liste/start/stop) |
| Démarrage auto | ✅ XDG autostart, cron, services utilisateur | ✅ LaunchAgents |
| Logiciels installés | ✅ dpkg/rpm/pacman/flatpak | ✅ Homebrew |
| Réseau (connexions, ping, traceroute, DNS, test de port) | ✅ | ✅ |
| Écran (capture JPEG, choix du moniteur, contrôle souris/clavier/tactile, plein écran, capture PNG, enregistrement WebM) | ✅ X11/Wayland selon outils | capture ✅, contrôle ❌ |
| Mur d'écrans (vignettes live de toutes les machines) | ✅ | ✅ |
| Audio (PCM système/micro via parec, lecture WebAudio) | ✅ | ❌ |
| Bureau distant H.264 | ❌ (JPEG à la place) | ❌ |
| Registre | ❌ (n'existe pas ; erreur explicite) | ❌ |
| Outils d'administration | sous-ensemble natif (utilisateurs, cron, journald, ufw, lsblk, paquets, jobs) | ❌ sauf shell |

## 5. Limites connues

- L'interface d'administration est un sous-ensemble : chaque commande `admin.*` sans
  équivalent Linux renvoie un message explicite au lieu d'échouer silencieusement.
- Le flux écran Linux est en JPEG (pas de H.264) : le dashboard gérait déjà ce repli.
- L'audio Linux est du PCM brut : la lecture navigateur utilise WebAudio.
- Webcam et proxy SOCKS5 dans l'UI du navigateur ne sont pas portés (pas d'accès
  matériel/brut depuis un onglet web) ; l'enregistrement AVI est remplacé par WebM.
- Android/iOS ne peuvent pas exécuter d'agent (sandbox, arrière-plan limité) : la version
  mobile est le dashboard installable en PWA.

## 6. Ajouts de l'édition Linux au-delà du portage

- Dashboard web responsive (ordinateur, téléphone, PWA) localisé FR/EN, avec palette de
  commandes, mur d'écrans, favoris/tags/notes, diff, comparaison de dossiers, multi-sélection,
  WebDAV, 2FA TOTP, rôle lecture seule et audit vérifiable.
- Builder d'agents en ligne (Linux `.sh` / Windows `.bat`+`.vbs`), mise à jour d'agent à
  distance, port unique TLS multiplexé (site + agents sur 4444).
- Suite d'auto-tests sans dépendance (`packaging/verify.sh` / `verify.ps1`).

## 7. Arborescence livrée

```
linux/
  RemoteAdmin.Linux.sln
  src/RemoteAdmin.Shared/          cœur du protocole (copié du Windows)
  src/RemoteAdmin.Agent.Linux/     agent console multi-plateforme
  src/RemoteAdmin.Server.Linux/    serveur headless + dashboard web (wwwroot/)
  packaging/                       systemd, scripts d'installation, build.sh
mobile/
  index.html ...                   application PWA « lanceur » de dashboards
```
