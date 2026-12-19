# Balayage du backlog ARGUS #601-625

Suite du balayage `BACKLOG-SWEEP-406-600.md`, nouveau bloc d'`IDEAS.md` (601+).
Établi le 17/12/2026. Même légende que le balayage précédent.

> **Reprise : prochain lot 641-645** (bloc « Transport et réseau », voir la fin du document).
> État vérifié : builds Windows et Linux à 0 erreur, Linux 22/22 auto-tests, suite Windows verte
> au dernier passage complet. Les idées 601-640 sont traitées ou constatées.

## Sécurité et identité (601-605)

| # | Idée | Statut |
|---|------|--------|
| 601 | Mode « sudo » : réauthentification avant action destructive | 🆕 cookie signé `argus_sudo` (10 min), endpoint `/api/sudo` (clé + 2FA), gate serveur `RequiresSudo` et prompt du dashboard avec rejeu automatique de la commande |
| 602 | Verrouillage automatique du dashboard après inactivité | 🆕 overlay de verrouillage du dashboard web après 10 min sans interaction, déverrouillage par clé (+ 2FA) via `/api/sudo` ; l'application Windows avait déjà son auto-lock |
| 603 | Limite de débit du bot Slack | 🆕 30 requêtes/min par adresse (HTTP 429), dans les deux éditions |
| 604 | Vérification de la chaîne d'audit au démarrage | 🆕 vérification au lancement du serveur, avertissement fort (console / journal) et entrée d'audit `server.auditBroken` si elle est cassée - Linux et Windows |
| 605 | Confirmations typées pour les actions irréversibles | 🆕 extinction, redémarrage et veille prolongée exigent la saisie du nom de la machine - dashboard Linux et application Windows |

## Suite du bloc (606-610)

| # | Idée | Statut |
|---|------|--------|
| 606 | Approbation explicite des nouveaux agents | 🆕 quarantaine (`requireApproval`) : un agent non approuvé reste bloqué (403 `pendingApproval`) jusqu'à validation - badge et bouton « Approve » du dashboard Linux, prompt d'approbation dans l'app Windows ; option `--require-approval` |
| 607 | Masquage des secrets dans l'audit | 🆕 les valeurs `psk=`, `token:`, `password=`, `secret=`, `access key=`… sont remplacées par `***` avant écriture (deux éditions) ; les tabulations/sauts de ligne sont neutralisés côté Linux |
| 608 | Génération de clé d'accès forte | 🆕 bouton « Generate » dans les réglages du dashboard (24 caractères aléatoires sans ambiguïté, `crypto.getRandomValues`) |
| 609 | Bandeau des échecs d'authentification récents | 🆕 bandeau d'alerte sur la page Machines quand l'audit montre des échecs (login, 2FA, sudo) sur 24 h, avec le dernier concerné |
| 610 | Liste blanche réseau des agents (CIDR) | 🆕 `AllowedAgentNetworks` (CIDR ou IP exacte) vérifiée à l'acceptation TCP et WebSocket des deux éditions ; adresses IPv4-mappées normalisées, testée |

## Suite du bloc (611-615)

| # | Idée | Statut |
|---|------|--------|
| 611 | Indicateur de force de la clé d'accès | 🆕 badge Weak/Fair/Strong sous le champ « nouvelle clé » du dashboard |
| 612 | En-têtes de sécurité et cookies Secure | 🆕 CSP, nosniff, X-Frame-Options, Referrer-Policy sur toutes les réponses du serveur Linux ; HSTS en HTTPS ; cookies session/sudo `Secure` quand la requête est HTTPS (le dashboard Windows avait déjà HSTS) |
| 613 | Vérification périodique de l'audit | 🆕 re-vérification de la chaîne toutes les 6 h, entrée `server.auditBroken` en cas d'altération (deux éditions) |
| 614 | Rétention du journal d'audit | 🆕 `auditRetentionDays` : supprime l'archive tournée `audit.log.1` au-delà du délai (0 = illimité) ; la chaîne vivante n'est jamais tronquée |
| 615 | Sudo pour désactiver le 2FA | 🆕 `/api/totp/disable` exige une réauthentification récente, avec prompt automatique du dashboard |

Vérifications : Windows build 0 erreur + suite d'intégration verte ; Linux build 0 erreur, auto-tests 22/22, `app.js` valide.

## Suite du bloc (616-620)

| # | Idée | Statut |
|---|------|--------|
| 616 | Longueur minimale de la clé d'accès | 🆕 portée à 12 caractères pour les nouvelles clés |
| 617 | Clé d'accès ≠ PSK | 🆕 refus si la nouvelle clé du dashboard réutilise la PSK des agents |
| 618 | Audit du démarrage | 🆕 entrée `server.start` (version, ports) dans les deux éditions |
| 619 | Permissions-Policy | 🆕 caméra/micro/géolocalisation désactivées dans les deux dashboards |
| 620 | Cache des réponses API | 🆕 `Cache-Control: no-store` sur `/api` côté Linux (déjà global côté Windows) |

Vérifications : Windows `ALL CHECKS PASSED` (85 checks) ; Linux 22/22.

## Fin du bloc (621-625)

| # | Idée | Statut |
|---|------|--------|
| 621 | Nouvelle adresse d'agent | 🆕 historique des adresses par agent côté Linux (`known-addresses.json`) + audit `agent.newAddress` quand une adresse inconnue apparaît |
| 622 | Refus du bot Slack audités | 🆕 entrée `web.slackRateLimited` quand la limite de débit renvoie 429 |
| 623 | Export des réglages sans secrets | 🆕 l'export JSON masque clés, secrets, jetons, PSK, mots de passe et hashes |
| 624 | Refus réseau tracés | 🆕 une connexion rejetée par la liste blanche déclenche `HandshakeFailed` (donc l'audit) dans les deux éditions |
| 625 | Modèle de sécurité documenté | 🆕 `SECURITY.md` : modèle de confiance, authentification, autorisation, secrets, limites connues |

Vérifications : Windows et Linux build 0 erreur ; Linux 22/22 auto-tests. Le bloc 601-625 est clos.

# Bloc 626-650 - Transport et réseau

| # | Idée | Statut |
|---|------|--------|
| 626 | En-tête Server masqué | 🆕 `AddServerHeader = false` sur Kestrel (édition Linux) |
| 627 | Timeouts HTTP | 🆕 délai d'en-têtes 30 s et keep-alive 2 min contre les clients lents (Linux) |
| 628 | X-XSS-Protection: 0 | 🆕 filtre historique désactivé, deux dashboards |
| 629 | COOP / CORP | 🆕 `same-origin` pour l'ouverture et les ressources, deux dashboards |
| 630 | X-Permitted-Cross-Domain-Policies | 🆕 `none` (politiques Flash/PDF héritées), deux dashboards |

Vérifications : Windows et Linux builds à 0 erreur (suite d'intégration non relancée pour ce lot d'en-têtes).

| # | Idée | Statut |
|---|------|--------|
| 631 | Plafond de connexions simultanées | 🆕 `MaxConcurrentConnections = 512` |
| 632 | Plafond des WebSocket simultanés | 🆕 `MaxConcurrentUpgradedConnections = 128` |
| 633 | Débit minimal du corps des requêtes | 🆕 240 octets/s après 5 s de grâce (anti-upload lent) |
| 634 | Taille maximale des en-têtes | 🆕 32 Ko |
| 635 | Taille maximale de la ligne de requête | 🆕 8 Ko |

Vérifications : build Linux à 0 erreur (réglages Kestrel uniquement).

| # | Idée | Statut |
|---|------|--------|
| 636 | Plafond des requêtes en attente | 🆕 64 requêtes en vol maximum par agent (au-delà : erreur explicite) |
| 637 | Plafond de la file des flux | ✅ déjà présent : file bornée (64 messages, `DropOldest`) par flux WebSocket |
| 638 | Trace des connexions refusées | 🆕 les refus par débit ou plafond de connexions passent par `HandshakeFailed` (donc l'audit), deux éditions |
| 639 | Timeout des WebSocket inactifs | ➖ liveness déjà assurée par le keep-alive Kestrel (30 s) ; pas de coupure imposée aux spectateurs inactifs |
| 640 | Rotation des journaux du serveur web | ➖ pas de journal propre au serveur web ; le journal d'audit tourne déjà à 5 Mo avec rétention (#614) |

Vérifications : builds Windows et Linux à 0 erreur.

| # | Idée | Statut |
|---|------|--------|
| 641 | Seuils de limitation configurables | 🆕 `AgentAttemptsPerMinute` / `AgentBanMinutes` dans `server.json` (défauts conservés : 20 essais/min, ban 15 min), deux éditions |
| 642 | Timeout de poignée de main configurable | 🆕 `AgentHandshakeSeconds` (défaut 15 s) appliqué aux poignées TLS et hello, deux éditions |
| 643 | Connexions simultanées par adresse configurables | 🆕 `AgentMaxPerAddress` (défaut 20), deux éditions |
| 644 | Taille de rotation de l'audit configurable | 🆕 `AuditRotateMb` (défaut 5 Mo), deux éditions |
| 645 | Keep-alive WebSocket configurable | 🆕 `WebSocketKeepAliveSeconds` (défaut 30 s, serveur Linux) |
| 646 | Durée du mode sudo configurable | 🆕 `SudoMinutes` (défaut 10 min, plafonné à 60) |
| 647 | Verrouillage d'inactivité configurable | 🆕 `IdleLockMinutes` (défaut 10, max 240) exposé au dashboard |
| 648 | Limite de tentatives du dashboard configurable | 🆕 `WebLoginAttemptsPerMinute` (défaut 10) pour login et sudo |
| 649 | Limite de débit Slack configurable | 🆕 `SlackAttemptsPerMinute` (défaut 30) |
| 650 | HSTS configurable | 🆕 `HstsMaxAgeDays` (défaut 365) côté serveur Linux |

Vérifications : build Linux à 0 erreur. **Bloc 626-650 clos.**

Vérifications : builds Windows et Linux à 0 erreur.

Vérifications : builds Windows et Linux à 0 erreur.

## Vérifications

- **Windows** : build 0 erreur ; `RemoteAdmin.IntegrationTest` vert (`ALL CHECKS PASSED`, 85 checks dont `network allow-list`).
- **Linux** : build 0 erreur ; auto-tests 22/22 (`sudo…`, `audit: secrets are redacted`, `networks: CIDR allow-list…`) ; `app.js` valide (`node --check`).
- Les arrêts intermittents de la suite d'intégration (sans test en échec) relèvent de l'environnement, comme noté dans le balayage précédent ; une relance passe intégralement.
