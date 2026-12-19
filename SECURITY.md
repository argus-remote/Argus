# Modèle de sécurité d'Argus

Ce document résume les garanties offertes par Argus et leurs limites. Il s'applique aux
trois éditions (`windows/`, `linux/`, `mobile/`).

## Modèle de confiance

- **L'agent se connecte en sortie** vers le serveur : aucun port entrant n'est ouvert sur
  les machines administrées.
- **Le relais est aveugle** : il ne transporte que des octets TCP ; le chiffrement de bout
  en bout est assuré par TLS entre l'agent et le serveur.
- **Le serveur est l'autorité** : il valide l'identité des agents, applique le rôle lecture
  seule, écrit l'audit et héberge le dashboard.

## Authentification des agents

- Certificat serveur épinglé côté agent (empreinte SHA-256), mTLS optionnel (allow-list
  d'empreintes ou CA interne `client-ca.pfx`), PSK optionnelle, nonce anti-rejeu.
- Limitation de débit par adresse, bannissement temporaire, nombre maximal de connexions
  par agent et au total, liste blanche réseau optionnelle (CIDR).
- Mode quarantaine : un nouvel agent peut être maintenu hors service jusqu'à approbation.

## Authentification du dashboard

- Clé d'accès (hachée SHA-256 dans `server.json`, jamais stockée en clair) + TOTP
  optionnel avec codes de secours et code d'accès temporaire.
- Sessions par cookie signé HMAC (12 h par défaut), verrouillage d'inactivité, mode
  « sudo » pour les actions destructrices, verrouillage après échecs répétés.
- API de scripts : en-tête `X-Argus-Key` (HTTPS) ou bot Slack authentifié par signature.

## Autorisation

- Rôle lecture seule global : les commandes destructrices sont refusées côté serveur.
- Rôle invité côté agent : limité aux commandes de consultation.
- Les WebDAV, transferts de fichiers et mises à jour d'agent passent par les mêmes
  contrôles que les commandes.

## Secrets et données

- `client.json` : PSK protégée par DPAPI (Windows). `server.json` : secrets en clair,
  fichier protégé par les permissions du système - ne jamais le publier.
- Les secrets sont masqués dans les journaux et dans l'export des réglages.
- L'audit (`audit.log`) est chaîné par hash SHA-256, vérifié au démarrage et périodiquement ;
  la rétention configurable ne purge que les archives tournées.

## Limites connues

- L'agent s'exécute avec les droits du compte qui le lance : un agent compromis donne ces
  droits.
- Un serveur compromis voit tout ce que voient les agents qu'il administre.
- Pas de bac à sable : les commandes lancées sur une cible s'exécutent réellement.
- La compression vidéo/audio et certains pilotes dépendent du système hôte.
- Argus ne contourne ni le pare-feu ni les politiques d'entreprise : n'administrez que des
  machines que vous possédez ou êtes autorisé à administrer.

## Signaler une vulnérabilité

Ouvrez un ticket privé via GitHub (security advisory) sur le dépôt du projet avec une
description, les versions concernées et une reproduction. Pas de divulgation publique avant
correction.
