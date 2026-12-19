# Argus Mobile

Application mobile d'Argus : un **dashboard installable (PWA)** qui ouvre un ou plusieurs
serveurs Argus. C'est la « version mobile » du projet - un téléphone ne peut pas héberger
d'agent (sandbox, arrière-plan restreint), il pilote les machines.

## Installation

1. Le serveur Linux sert déjà cette application : ouvrez
   `http://<serveur>:8080/mobile/` sur le téléphone.
   (Ou hébergez ce dossier sur n'importe quel serveur statique.)
2. Ajoutez votre serveur (nom + URL), puis ouvrez-le.
3. Menu du navigateur → **Ajouter à l'écran d'accueil** (Android/Chrome) ou
   **Partager → Sur l'écran d'accueil** (iOS/Safari).

Le dashboard du serveur est lui-même installable : depuis la page du dashboard,
« Ajouter à l'écran d'accueil » ouvre directement l'interface complète.

## HTTPS

Sur un réseau local, `http://` fonctionne. Hors du réseau, utilisez HTTPS : le serveur
Argus expose déjà le dashboard en HTTPS sur le port des agents (ex. `https://<ip-publique>:4444/`,
certificat auto-signé à accepter une fois), ou mettez un reverse proxy (Caddy, nginx,
Traefik…) devant `argus-server`. Les service workers et l'installation PWA exigent
`https://` (ou `localhost`).

Exemple Caddy :

```
argus.example.net {
    reverse_proxy 127.0.0.1:8080
}
```

## Fichiers

| Fichier | Rôle |
| --- | --- |
| `index.html` | écran d'accueil : liste des serveurs enregistrés, avec disponibilité et latence (sonde sur `/icon.svg`, sans CORS) |
| `manifest.webmanifest` | métadonnées PWA (nom, icônes, mode standalone) |
| `sw.js` | service worker : cache de l'interface hors ligne |
| `icon.svg`, `icon-maskable.svg` | icônes |
| `android/` | coque native Android (WebView, APK optionnel) |
| `ios/` | coque native iOS (WKWebView, projet Xcode) |

## Coques natives (optionnel)

La PWA reste la voie recommandée : elle s'installe sur Android et iPhone sans
store ni outil de build. Les dossiers `android/` et `ios/` contiennent des
wrappers minimaux (WebView uniquement, aucune dépendance tierce) pour ceux qui
veulent un APK ou une app iOS. Ils se compilent respectivement avec le SDK
Android/JDK 17 et sur macOS avec Xcode - voir leurs README respectifs.
