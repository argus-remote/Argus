# Argus

**Administration à distance auto-hébergée, chiffrée de bout en bout** - l'agent se connecte en
sortie au serveur, aucun port entrant n'est nécessaire sur les machines administrées.

## Les trois éditions

| Dossier | Édition | Technologie |
| --- | --- | --- |
| `windows/` | Édition d'origine (Windows 10/11) | C# .NET 8 · WinForms |
| `linux/` | Édition Linux + dashboard web (ordinateur et téléphone) | C# .NET 8 · ASP.NET Core · PWA |
| `mobile/` | Application mobile (dashboard installable) | PWA HTML/JS |


## L'édition Linux en bref

- **Agent** console : fichiers, processus, services systemd, shell, écran (X11/Wayland),
  audio, réseau, registre (agents Windows), outils d'administration, et macOS en best effort.
- **Serveur** headless : dashboard web responsive **FR/EN**, agents TLS sur le **même port**
  que le site (multiplexage ALPN), mTLS/PSK/2FA, rôle lecture seule, audit chaîné.
- **Builder d'agents** intégré : paquets Linux (`.sh` + systemd) ou Windows (`.bat`/`.vbs`),
  avec autostart, keepalive, certificat mTLS, expiration…
- **WebDAV** pour monter les fichiers distants, mise à jour d'agent à distance, mur d'écrans.

Démarrage rapide :

```bash
cd linux
dotnet build RemoteAdmin.Linux.sln -c Release
dotnet run --project src/RemoteAdmin.Server.Linux -- --port 4444 --web-port 8080 \
  --access-key 'ma-cle' --psk 'ma-psk'
```

Puis ouvrir <http://localhost:8080/> (ou <https://ip-publique:4444/> depuis le téléphone,
port redirigé sur la box), et lancer sur la machine cible :

```bash
./argus-agent --server ip-du-serveur:4444 --psk 'ma-psk'
```

## Documentation

- `linux/README.md` - guide complet de l'édition Linux (démarrage, déploiement, dashboard, sécurité, dépannage).
- `mobile/README.md` - installation de l'appli mobile.
- `ANALYSE-PORTAGE.md` - analyse du portage Windows → Linux/mobile et limites connues.
- `windows/README.md` - documentation de l'édition d'origine.

## Vérifications

```bash
cd linux
./packaging/verify.sh          # build + 17 auto-tests
./packaging/validate-linux.sh  # contrôle de l'hôte Linux cible
```

## Sécurité

Usage réservé aux machines que vous possédez ou que vous êtes autorisé à administrer.
L'auteur décline toute responsabilité en cas de mauvais usage.
