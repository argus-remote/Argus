# Argus - édition Linux (serveur web + agent)

Portage Linux du projet Windows : serveur **headless** avec dashboard web responsive
(utilisable sur ordinateur et téléphone), et agent console natif Linux.

> **Usage responsable.** Argus sert à administrer des machines que vous possédez ou que
> vous êtes autorisé à gérer. L'auteur décline toute responsabilité en cas de mauvais usage.

## Contenu

```
linux/
  RemoteAdmin.Linux.sln
  src/
    RemoteAdmin.Shared/          protocole, DTO, certificats (portable)
    RemoteAdmin.Agent.Linux/     agent console (Linux, macOS best effort)
    RemoteAdmin.Server.Linux/    serveur ASP.NET Core + dashboard web (wwwroot/)
    RemoteAdmin.SelfTest/        auto-tests sans dépendance (dotnet run --project src/RemoteAdmin.SelfTest)
  packaging/
    argus-agent.service          unité systemd de l'agent
    argus-server.service         unité systemd du serveur
    install-agent.sh / install-server.sh
    uninstall-agent.sh / uninstall-server.sh
    build.sh                     publication par plateforme
```

## Démarrage rapide

### 0. Paquets prêts à l'emploi

`dist/Argus.Agent-linux-x64.zip` (agent autonome, 67 Mo) et
`dist/Argus.Server-linux-x64.zip` (serveur + dashboard + packaging + mobile).
Reconstruits avec `packaging/build.sh` ou `dotnet publish` (voir § 1).

### 1. Compiler

```bash
# Linux (natif)
dotnet build RemoteAdmin.Linux.sln -c Release

# ou publication autonome par plateforme :
./packaging/build.sh                      # cible de la machine
./packaging/build.sh --target linux-arm64  # Raspberry Pi / ARM
./packaging/build.sh --target osx-arm64    # Mac (best effort)
```

Sorties : `dist/agent-<cible>/argus-agent` et `dist/server-<cible>/argus-server`.

### 2. Lancer le serveur

```bash
./argus-server --port 4444 --web-port 8080 --access-key 'clé-longue-et-unique' --psk 'psk-partagée'
```

Au premier démarrage :

- `server.pfx` est créé (certificat TLS du serveur, empreinte affichée dans la console) ;
- `server.json` stocke la configuration (port, hash de la clé d'accès, PSK…) ;
- si aucune clé d'accès n'est fournie, une est générée et **affichée une seule fois**.

Dashboard : <http://localhost:8080/> - ouvrez-le sur le téléphone en pointant le serveur,
puis « Ajouter à l'écran d'accueil » pour l'installer (PWA).

Options en ligne de commande : `--port`, `--web-port`, `--web-bind any|localhost`,
`--psk`, `--access-key`, `--tls13-only`.

`server.json` (exemple) :

```json
{
  "port": 4444,
  "webPort": 8080,
  "webBind": "any",
  "autoStart": true,
  "psk": "change-me",
  "tls13Only": false,
  "strictVersions": false,
  "useClientCa": false,
  "allowedClientFingerprints": [],
  "sessionHours": 12
}
```

### 3. Déployer l'agent

Sur la machine à administrer :

```bash
sudo ./install-agent.sh mon-serveur.example.net:4444 --psk 'psk-partagée' --name 'ma-machine'
```

ou sans service systemd :

```bash
./argus-agent --server mon-serveur.example.net:4444 --psk 'psk-partagée'
```

`client.json` (à côté de l'exécutable) :

```json
{
  "hosts": ["mon-serveur.example.net:4444", "[2001:db8::1]:4444"],
  "reconnectDelayMs": 5000,
  "name": "ma-machine",
  "psk": "psk-partagée",
  "pinnedFingerprint": "A1B2…",
  "logToFile": true
}
```

La PSK peut aussi venir de l'environnement (`ARGUS_PSK`), `client.pfx` active le mTLS.

L'agent se connecte en sortie : seul le serveur doit être joignable (NAT, CGNAT et
IPv6 sont gérés par la liste `hosts`, avec backoff + jitter).

### 4. Installation en service

```bash
# serveur (utilisateur système argus, config dans /var/lib/argus)
sudo ./install-server.sh --port 4444 --web-port 8080 --psk 'psk-partagée'

# agent
sudo ./install-agent.sh 10.0.0.5:4444 --psk 'psk-partagée'
```

Journal : `journalctl -u argus-server -f` / `journalctl -u argus-agent -f`.

## Accès depuis l'extérieur (téléphone, hors Wi-Fi)

Le serveur sert le site **sur le même port que les agents** : un navigateur qui se
connecte en TLS sur le port 4444 est redirigé vers le dashboard en HTTPS, tandis qu'un
agent Argus utilise le protocole agent (multiplexage ALPN). Un seul port public suffit.

1. Sur la box : redirigez le port **4444** (TCP) vers l'IP locale du serveur.
2. Depuis le téléphone : ouvrez **https://<votre-ip-publique>:4444/**
3. Le certificat est auto-signé (server.pfx) : acceptez l'avertissement une fois
   (« Paramètres avancés » → « Continuer »), puis installez la page en PWA.
4. Même adresse pour les agents déployés : `argus-agent --server <ip-publique>:4444`.

Options utiles :

- `--no-unified-port` pour désactiver le multiplexage (site uniquement sur `--web-port`).
- Le mode mTLS (certificats clients) désactive le multiplexage : les navigateurs ne
  présentent pas de certificat client, gardez alors un port dédié au site.
- Derrière un nom de domaine, un reverse proxy (Caddy, nginx) donnera un vrai certificat
  et supprimera l'avertissement du navigateur.

## Validation sur une vraie machine Linux

Avant de déployer, vérifiez l'hôte avec le script fourni :

```bash
./packaging/validate-linux.sh
```

Il liste, fonction par fonction, les outils présents ou manquants : systemd, capture
d'écran (import/grim/ffmpeg), contrôle (xdotool/ydotool), audio (parec/pactl),
presse-papiers, corbeille, cron, journald, ufw, lsblk, smartctl… et conclut si la machine
est prête. L'agent fonctionne sans les outils optionnels : les actions concernées
renvoient simplement un message clair.

## Dashboard web

| Onglet | Fonctions |
| --- | --- |
| Machines | liste en temps réel (nom, utilisateur, OS, adresse, trafic), favoris ⭐, tags et notes persistants |
| Overview | infos système et matériel, sessions, variables d'environnement, presse-papiers, message, verrouillage/redémarrage/extinction |
| Screen | flux JPEG, choix du moniteur, qualité/FPS/largeur, contrôle souris+clavier (tactile sur téléphone), plein écran, capture PNG, enregistrement WebM, son PC/micro |
| Files | navigation, téléchargement, upload, édition texte, création, renommage, suppression (corbeille), recherche, ZIP de dossier, hash, propriétés, ACL, extraction, diff de fichiers, comparaison de dossiers, montage WebDAV (lecteur réseau en lecture seule) |
| Shell | sessions bash/sh/zsh/pwsh/python interactives |
| Processes | liste CPU/RAM, filtre, kill d'arbre |
| Services | systemd : start/stop/restart |
| Startup | entrées de démarrage automatique (autostart XDG, cron, services utilisateur) avec suppression |
| Software | paquets installés (dpkg/rpm/pacman/brew/flatpak) avec désinstallation |
| Network | connexions actives, ping, traceroute, DNS, test de port |
| Registry | ruches et valeurs (agents Windows uniquement) |
| Admin | utilisateurs, pare-feu, disques/volumes, mises à jour, journal systemd, shell admin |

Un **builder d'agent** (bouton « Build agent… ») génère un paquet de déploiement prêt à installer, pour cible **Linux ou Windows** : config, certificat mTLS optionnel, scripts d'installation/désinstallation, keepalive et démarrage automatique. Pour Windows, les scripts sont de purs `.bat`/`.vbs` (aucun PowerShell requis, aucun droit administrateur).

L'auth se fait par clé d'accès (cookie signé HMAC, 12 h) et TOTP facultatif
(`dashboardTotpSecret` dans `server.json`, compatible applications d'authentification).

Un **bot Slack** peut piloter le serveur depuis un salon : configurez
`slackSigningSecret` dans `server.json` et pointez une slash command Slack vers
`https://<serveur>:<port-web>/api/slack/command`. Commandes : `clients`,
`info <agent>`, `ping <agent>`, `run <agent> <commande>` (bloqué en lecture seule).
Les requêtes sont vérifiées par signature HMAC (fenêtre de 5 minutes).

**Home Assistant** : `GET /api/ha/state` renvoie l'état du parc en JSON
(`online`, `total`, `machines[]`), authentifié par le cookie de session ou l'en-tête
`X-Argus-Key` (la clé d'accès brute, en HTTPS). Renseignez aussi `haWebhookUrl` dans
`server.json` pour pousser un événement à chaque connexion/déconnexion d'agent :

```yaml
# configuration.yaml
rest:
  - resource: https://<serveur>:8080/api/ha/state
    headers: { X-Argus-Key: !secret argus_key }
    verify_ssl: false
    scan_interval: 30
    sensor:
      - name: "Argus agents en ligne"
        value_template: "{{ value_json.online }}"
automation:
  - alias: "Argus - agent connecté"
    trigger: { platform: webhook, webhook_id: argus }
    action:
      - service: notify.persistent_notification
        data: { message: "{{ trigger.json.online }}/{{ trigger.json.total }} agents en ligne" }
```

## Réglages `server.json`

Tous optionnels - les valeurs par défaut s'appliquent quand le champ est absent ou à 0.

| Réglage | Effet |
| --- | --- |
| `requireApproval`, `approvedAgents` | Quarantaine des nouveaux agents jusqu'à approbation |
| `allowedAgentNetworks` | Liste blanche CIDR des connexions d'agents (vide = tout accepter) |
| `agentAttemptsPerMinute`, `agentBanMinutes` | Seuils de limitation de débit par adresse |
| `agentHandshakeSeconds` | Timeout des poignées TLS + hello |
| `agentMaxPerAddress` | Connexions simultanées par adresse |
| `auditRetentionDays`, `auditRotateMb` | Rétention de l'archive et taille de rotation du journal d'audit |
| `slackSigningSecret`, `slackAttemptsPerMinute` | Bot Slack (désactivé sans secret) et sa limite de débit |
| `haWebhookUrl` | Événement poussé vers Home Assistant à chaque connexion d'agent |
| `webLoginAttemptsPerMinute` | Tentatives de login/sudo par adresse et par minute |
| `sudoMinutes` | Durée du mode sudo (1-60 min) |
| `idleLockMinutes` | Verrouillage automatique du dashboard (1-240 min) |
| `hstsMaxAgeDays` | Durée HSTS en HTTPS |
| `websocketKeepAliveSeconds` | Intervalle de keep-alive des WebSocket |

## Sécurité

- TLS 1.2/1.3, certificat serveur épinglé côté agent, mTLS optionnel (allow-list ou CA interne
  `client-ca.pfx`), PSK optionnelle, nonce anti-replay, limitation de débit par adresse.
- Le dashboard n'est jamais exposé par l'agent : seul le port d'écoute du serveur est ouvert.
- `client.json` est écrit avec les permissions `600` ; évitez d'y laisser la PSK en clair
  quand `ARGUS_PSK` peut être injectée par systemd (`Environment=` ou fichier d'environnement).
- Audit chaîné par hash SHA-256 dans `audit.log` (vérifiable depuis l'onglet serveur).
- Rôle lecture seule : `"readOnly": true` dans `server.json` (ou `--read-only` en ligne de
  commande) bloque toutes les actions destructrices côté serveur, y compris le shell,
  l'envoi de saisie et l'upload : seules les commandes de consultation passent.

## Plates-formes

| Cible | Agent | Dashboard |
| --- | --- | --- |
| Linux x64 / arm64 | ✅ complet | ✅ |
| Linux arm (Raspberry Pi 32 bits) | ✅ `--target linux-arm` (build.sh détecte armv6/armv7) | ✅ |
| macOS x64 / arm64 | ⚠️ best effort (fichiers, shell, écran en lecture, services launchd) | ✅ |
| Android / iOS | ❌ (impossible d'héberger un agent) | ✅ PWA (`mobile/`) |
| Windows | utiliser `windows/` (édition d'origine) | ✅ navigateur |

### Raspberry Pi / IoT

- Compiler sur la machine cible : `./packaging/build.sh` détecte `aarch64` (arm64) et
  `armv7l`/`armv6l` (arm 32 bits) ; sinon `--target linux-arm64` ou `--target linux-arm`.
- Un Pi 3/4/5 en 64 bits est recommandé (runtime .NET 8 complet) ; en 32 bits, préférer
  la version `linux-arm` publiée en self-contained.
- Installer l'agent en service : `sudo ./packaging/install-agent.sh` puis
  `sudo systemctl enable --now argus-agent` (voir `argus-agent.service`).
- Économie d'énergie : le serveur n'a pas de dépendance cloud ; l'agent se reconnecte
  seul après une coupure réseau (backoff + jitter), utile sur Wi-Fi instable.

## Différences avec l'édition Windows

- Pas de registre, pas de WMI, pas de Media Foundation : chaque commande sans équivalent
  renvoie une erreur explicite au lieu d'échouer silencieusement.
- Le flux écran est en JPEG (pas de H.264), l'audio en PCM brut (parec).
- Pas d'enregistrement AVI ni de webcam pour l'instant.
- Le builder de client Windows (génération d'exe/installeurs) est remplacé par des scripts
  de déploiement (`install-agent.sh`) et la configuration `client.json`.

Voir `../ANALYSE-PORTAGE.md` pour l'analyse complète.
