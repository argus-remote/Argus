# Balayage du backlog ARGUS #406-600

Document de suivi du passage en revue des idées 406 à 600 de `IDEAS.md`.
Établi le 17/12/2026.

Légende :

- ✅ **existant** : fonctionnalité déjà présente dans le code avant le balayage.
- 🆕 **ajouté** : implémentée (ou étendue) pendant le balayage.
- ⚠️ **partiel** : approximation ou couverture incomplète.
- ➖ **non applicable** : hors du modèle (pas de service Windows, pas d'IA embarquée, intégration externe…).

Chaque lot a été compilé ; la suite `RemoteAdmin.IntegrationTest` a été verte sur les états vérifiés
(les exécutions interrompues l'ont été par des binaires réécrits en cours d'exécution, jamais par un test en échec).

## Bureau, vidéo et audio (406-420)

| # | Idée | Statut |
|---|------|--------|
| 406 | Chat pendant la session | 🆕 chat bidirectionnel opérateur ↔ cible |
| 407 | Glisser-déposer inverse | 🆕 distant → panneau local, et local → distant |
| 408 | Annotations enregistrées dans l'AVI | ✅ annotations incrustées dans les frames enregistrées |
| 409 | Historique des annotations par client | 🆕 persistance corrigée (bug de copie) + liste avec restauration |
| 410 | Mode avant/après (snapshot) | 🆕 Snapshot + mode A/B avec diviseur déplaçable |
| 411 | Curseur distant à haute fréquence | 🆕 flux curseur ~30 Hz (position + icône), overlay, incrusté dans les enregistrements |
| 412 | Ajustement exact de la fenêtre bureau | 🆕 mode d'affichage « Exact » (ratio du flux, sans zones mortes) |
| 413 | DPI par moniteur | 🆕 agent en DPI PerMonitorV2 (avec replis) |
| 414 | Rotation, zoom et pan | 🆕 rotation/zoom existaient ; ajout du pan (clic-molette) |
| 415 | Filtre de netteté pour le texte | ✅ case « Sharpen » + unsharp mask |
| 416 | Crop automatique des bords noirs | ✅ « Auto-crop » |
| 417 | Plein écran → haute fréquence | ✅ `IsFullscreenForeground` double la cadence |
| 418 | Mode bas débit 2G | 🆕 préréglage « 2G mode » (640 px, q20, 2 fps, 128 KB/s) |
| 419 | Économie d'énergie si batterie faible | ✅ `OnLowBattery` réduit la cadence |
| 420 | Test de latence visuel (horloge animée) | 🆕 horloge animée sur la cible et dans le dashboard + RTT |

## Fichiers et données (421-440)

| # | Idée | Statut |
|---|------|--------|
| 421 | Explorateur à onglets avec sessions sauvegardées | 🆕 onglets de sessions persistés (`file-sessions.json`) |
| 422 | Comparaison de fichiers avec merge visuel | 🆕 diff avec hunks, « Take left/right », résultat fusionné, sauvegarde |
| 423 | Lecture progressive d'une vidéo distante | 🆕 WebDAV avec Range + « Stream locally (browser) », `fs.download` offset/longueur |
| 424 | Montage d'une archive zip comme dossier | 🆕 parcours lecture seule d'un `.zip` (liste, lecture, téléchargement) |
| 425 | Recherche par signature binaire | ✅ « Find by signature… » |
| 426 | Éditeur avec coloration par langage | ✅ vue « Colors » colorisée par langage |
| 427 | Comparaison binaire hexadécimale | ✅ « Compare binary… » |
| 428 | Copie préservant timestamps et ACL | ✅ « Copy with ACL/timestamps » |
| 429 | File d'attente avec pause, reprise, priorité | 🆕 file centralisée (2 max), priorités, pause/reprise à l'offset, annulation réelle (`fs.cancel`) |
| 430 | Transferts planifiés (la nuit) | 🆕 planification étendue aux téléchargements multiples |
| 431 | Synchronisation avec exclusions | ✅ motifs d'exclusion dans « Sync folder » |
| 432 | Snapshot et restauration de dossier | ✅ « Snapshot folder (zip)… » / « Restore snapshot » |
| 433 | Recherche avancée (date, taille, attributs) | 🆕 filtre d'attributs ajouté (taille et date existaient) |
| 434 | Favoris de fichiers | ✅ « Bookmark selected file » |
| 435 | Aperçu PDF page par page et vidéo image par image | 🆕 lecteur image par image des AVI MJPEG ; PDF remis à la visionneuse système (pas de moteur PDF embarqué) |
| 436 | Hachage en streaming | ✅ `fs.hash` en flux |
| 437 | Split/join parallèle | ✅ découpe et concaténation (le parallélisme n'apporterait rien : source séquentielle) |
| 438 | Journal des opérations avec undo | 🆕 pile d'annulation (dossier, renommage, copie, upload) + journal existant |
| 439 | Notification de fin de transfert | ✅ notification tray + son |
| 440 | Montage croisé entre deux agents | 🆕 fenêtre « Cross-mount » à deux panneaux avec copie croisée |

## Processus et système (441-460)

| # | Idée | Statut |
|---|------|--------|
| 441 | Arbre des processus déplié par défaut avec recherche | 🆕 arbre activé par défaut (recherche existante) |
| 442 | Détection des processus qui redémarrent | ✅ Watchdog |
| 443 | Priorité persistante par nom de processus | ✅ règles `process=priority` persistées |
| 444 | Kill par nom | ✅ « Kill by name… » |
| 445 | Vue des threads avec CPU par thread | ✅ « Threads… » |
| 446 | Détection de fuite mémoire | 🆕 tendance par régression (mémoire privée + handles, agent Windows), rapport « Leaks… » ; côté Linux : compteurs privé/handles/threads de l'agent, analyseur du serveur, endpoint `/leaks` et bouton dashboard |
| 447 | Alerte si un processus critique disparaît | 🆕 le watchdog déclenche une notification tray |
| 448 | Services dépendants d'un processus | ✅ « Services… » |
| 449 | Redémarrage en cascade d'un service | ✅ « Restart tree » |
| 450 | Pilotes non signés chargés | ✅ « Driver signatures » |
| 451 | Détection de sections non image (injection) | 🆕 alerte élargie à toute région exécutable non-IMAGE |
| 452 | Comparaison de snapshots de processus | ✅ bouton Snapshot |
| 453 | Historique CPU par processus | ✅ historique + sparkline « CPU trend » |
| 454 | Limite de mémoire par job object | ✅ « Limits… » |
| 455 | Affinité CPU/NUMA | ✅ affinité CPU (NUMA non exposé par l'API standard) |
| 456 | Priorité I/O | ✅ combo + application |
| 457 | Suspendre les processus d'un utilisateur | ✅ « Suspend user… » |
| 458 | Redémarrage « safe » d'un service critique | ✅ « Restart tree » avec rapport détaillé |
| 459 | Ressources agrégées par session | ✅ vue « Session resources » |
| 460 | Espace cache/workspace par processus | 🆕 vue « Cache / workspace… » (mémoire, handles, threads, I/O, modules) |

## Admin, registre et matériel (461-480)

| # | Idée | Statut |
|---|------|--------|
| 461 | Diff des variables d'environnement machine vs utilisateur | ✅ vue « Environment » |
| 462 | Gestion des raccourcis clavier | ✅ éditeur de raccourcis du dashboard |
| 463 | Tâches utilisateur vs machine | 🆕 colonnes « Run as » + « Scope » (schtasks /v), statut et action corrigés |
| 464 | Defrag/TRIM planifié par disque | 🆕 « Schedule optimize… » (tâche hebdomadaire SYSTEM) |
| 465 | Statut BitLocker sans exposer les clés | ✅ vue BitLocker |
| 466 | Secure Boot / TPM | ✅ vue dédiée |
| 467 | Pilotes via Windows Update | ✅ requête des mises à jour de pilotes |
| 468 | Inventaire logiciel avec delta des dates | 🆕 baseline par machine + colonne Δ (new/upgraded) |
| 469 | Désinstallation en masse | ✅ multi-sélection, un par un |
| 470 | Installation MSI silencieuse en masse | ✅ un ou plusieurs .msi |
| 471 | Gestion des clés de licence stockées | 🆕 installation/suppression de la clé produit (`slmgr /ipk` `/upk`) et export ; volet Licence du dashboard Linux |
| 472 | État des imprimantes réseau | ✅ imprimantes, statut, file |
| 473 | Erreurs matérielles (WHEA) | ✅ « Hardware errors » |
| 474 | Historique SMART et températures | 🆕 historique SMART persistant avec delta ; températures non exposées par la source actuelle |
| 475 | État UPS / batterie CMOS | 🆕 ligne secteur, état d'alimentation firmware, UPS (PnP) et note CMOS ; agent Linux `admin.battery` (/sys/class/power_supply) + volet Alimentation du dashboard |
| 476 | Périphériques USB connectés | ✅ vue « USB devices » |
| 477 | Profils d'alimentation | ✅ vue « Power » |
| 478 | Activation Windows / KMS | ✅ vue Activation |
| 479 | Partages NFS / WSL | 🆕 vue « NFS shares » (WSL déjà géré) |
| 480 | Services tiers et comptes associés | ✅ vue « Third-party services » |

## Shell et automatisation (481-500)

| # | Idée | Statut |
|---|------|--------|
| 481 | Onglets de shell persistants entre reconnexions | ✅ onglets sauvegardés/restaurés |
| 482 | Split panes | ✅ vue scindée |
| 483 | Recherche dans l'historique de toutes les sessions | ✅ recherche dans les historiques |
| 484 | Complétion basée sur l'historique | ✅ Tab |
| 485 | Alias persistants par agent | ✅ `aliases/<agent>.txt` |
| 486 | Fonctions shell sauvegardées | ✅ snippets, macros, alias |
| 487 | Exécution planifiée avec résultats archivés | ✅ « Run at… » + export de session |
| 488 | Sortie JSON affichée en tableau | ✅ « JSON → table » |
| 489 | Coloration des logs par niveau | ✅ ERROR/WARN/INFO/DEBUG + ANSI |
| 490 | Filtre grep intégré | 🆕 filtre regex avec préfixe `re:` |
| 491 | Mode watch | ✅ case Watch + intervalle |
| 492 | Exécution multi-agents avec sorties côte à côte | 🆕 fenêtre « Multi-agent shell » |
| 493 | Bouton copier la sortie | ✅ Copy / Copy all |
| 494 | Export HTML de la session | ✅ export HTML/texte |
| 495 | Menu contextuel (chemin, fichier mentionné) | ✅ copier/ouvrir le chemin mentionné, JSON → table |
| 496 | Chemins cliquables dans la sortie | 🆕 Ctrl+clic sur un chemin ouvre l'onglet Files |
| 497 | Élévation ponctuelle (UAC) | ✅ commande PowerShell élevée |
| 498 | Exécution ponctuelle en tant qu'autre utilisateur | ✅ `admin.runAs` |
| 499 | Historique par agent (pas global) | ✅ par machine, option « Share history » |
| 500 | Statistiques de durée par commande | ✅ journal de commandes avec moyennes/max |

## Dashboard et UX (501-520)

| # | Idée | Statut |
|---|------|--------|
| 501 | Sessions sauvegardées dans l'explorateur | ✅ (onglets de sessions, cf. #421) |
| 502 | Aperçu PDF page par page et vidéo image par image | ✅ (cf. #435) |
| 503 | Hachage en streaming | ✅ |
| 504 | Split/join parallèle | ✅ |
| 505 | Journal des opérations avec undo | ✅ (cf. #438) |
| 506 | Explorateur à onglets avec sessions sauvegardées | ✅ |
| 507 | Comparaison de fichiers avec merge visuel | ✅ |
| 508 | Lecture progressive d'une vidéo distante | ✅ |
| 509 | Montage d'une archive zip comme dossier | ✅ |
| 510 | Recherche par signature binaire | ✅ |
| 511 | Explorateur à onglets avec sessions sauvegardées | ✅ |
| 512 | Comparaison de fichiers avec merge visuel | ✅ |
| 513 | Lecture progressive d'une vidéo distante | ✅ |
| 514 | Montage d'une archive zip comme dossier | ✅ |
| 515 | Recherche par signature binaire | ✅ |
| 516 | Barre de progression des tâches longues | 🆕 barre indéterminée dans la barre inférieure (après 500 ms) |
| 517 | Journal d'activité temps réel (console) | ✅ onglet « Log » |
| 518 | Couleurs de tag auto-contrastées | ✅ `EnsureContrast` |
| 519 | Export d'une capture de l'application | ✅ « Save window screenshot… » |
| 520 | Mode démo avec données fictives | ✅ « Demo mode (fake clients) » |

## Flotte et multi-agents (521-540)

| # | Idée | Statut |
|---|------|--------|
| 521 | Groupes par OS et version | ✅ « Group by OS » |
| 522 | Vue arborescente des clients | 🆕 arbre tag → OS → machine (tags hiérarchiques), double-clic pour ouvrir |
| 523 | Recherches sauvegardées | ✅ préréglages de filtre |
| 524 | Comparaison de configuration entre agents | 🆕 « Compare two clients… » champ par champ avec Δ |
| 525 | Déploiement de script sur un groupe avec résultats | ✅ via le shell multi-agents |
| 526 | Inventaire matériel agrégé du parc | 🆕 « Fleet inventory & alerts… » (exportable CSV) |
| 527 | Alertes par seuil sur les métriques du parc | 🆕 disques sous le seuil par machine, RAM < 10 % libre |
| 528 | Historique de connexion par agent | ✅ compteur, dernière vue, audit |
| 529 | Notes et tickets par agent avec statut | ✅ note, tag, couleur, statut de ticket |
| 530 | Attribution d'agents à des opérateurs | ➖ aucun modèle de comptes opérateurs (rôle lecture seule global seulement) |
| 531 | Failover manuel d'un agent | ✅ « Move agent » : bascule d'un agent vers un autre serveur (`agent.reconnect`), le serveur actuel restant en secours |
| 532 | Export d'un rapport de parc (PDF/Excel) | ✅ export Excel multi-feuilles du parc (+ PDF par agent depuis #556) |
| 533 | Carte de chaleur des versions d'agent | 🆕 tableau coloré (verte/orange/rouge) avec part de chaque version |
| 534 | Plafond de connexions par agent | 🆕 `MaxConnectionsPerAgent` dans `server.json` |
| 535 | Rétention des données par agent | 🆕 « Prune agent data… » (historiques, alias, baselines, logs SMART) |
| 536 | Étiquettes hiérarchiques | 🆕 `site/rack/salle` imbriqués dans l'arbre |
| 537 | Import CSV d'agents existants | 🆕 « Import clients CSV… » (métadonnées machine) |
| 538 | Fusion de doublons dans la liste | 🆕 « Merge duplicate rows » (lignes mortes ; les connexions vivantes multiples restent distinctes) |
| 539 | Historique des actions par agent | ✅ audit par client |
| 540 | File de mise à jour avec priorité | ✅ file de mise à jour des agents obsolètes, triée du plus ancien au plus récent |

## Builder, déploiement et mises à jour (541-555)

| # | Idée | Statut |
|---|------|--------|
| 541 | Installeur avec configuration embarquée chiffrée | ✅ `client.json` embarqué, PSK protégée DPAPI |
| 542 | Choix du nom de service et description | ➖ l'agent n'est pas un service Windows |
| 543 | Icône par client | ✅ sélection d'icône |
| 544 | Informations de version éditables | ✅ version de fichier + métadonnées |
| 545 | Priorité de démarrage du service | ➖ pas de service ; priorité de processus réglable |
| 546 | Délai de démarrage aléatoire | ✅ délai ± aléatoire |
| 547 | Ports de secours et adresses multiples | ✅ hôtes multiples avec failover |
| 548 | Mode « sans service » (tâche planifiée) | 🆕 option d'autostart « Scheduled task » (+ suppression à la désinstallation) |
| 549 | Mode console cachée | ✅ lanceur caché, attributs masquables |
| 550 | Compilation durcie | ✅ single-file, ReadyToRun, compression, manifeste, sans symboles |
| 551 | Profils de déploiement dev/prod | ✅ profils export/import |
| 552 | Empreinte de build publiée | 🆕 SHA-256 de chaque fichier dans `build-report.json` (+ `.sha256` de l'archive) |
| 553 | Signature du manifeste de build | 🆕 `build-report.sig` (RSA PKCS#1 SHA-256) avec le certificat de signature |
| 554 | Auto-mise à jour du builder | ➖ le builder est livré avec le serveur |
| 555 | Export JSON de la configuration pour audit | ✅ profils de configuration |

## Audit, rapports et observabilité (556-565)

| # | Idée | Statut |
|---|------|--------|
| 556 | Rapport PDF par agent | 🆕 générateur PDF sans dépendance (`PdfReport`) : rapport par agent (identité, matériel, disques, top processus) côté Windows, endpoint `/report.pdf` côté Linux |
| 557 | Export Excel multi-feuilles | 🆕 `XlsxWriter` + « Export fleet report (Excel)… » (3 feuilles), testé |
| 558 | Journal des commandes avec temps de réponse | ✅ journal avec durées par commande |
| 559 | Rapport de bande passante par agent | 🆕 « Traffic report… » (octets par agent, CSV) |
| 560 | Rapport des incidents | 🆕 « Incidents report… » depuis `audit.log` |
| 561 | Statistiques par opérateur | ✅ « Operator statistics… » |
| 562 | Journal des mises à jour d'agents | ✅ « Agent update journal… » |
| 563 | Rapport de conformité signé | ✅ export chiffré + signé, rapport de conformité |
| 564 | Horodatage des exports | ✅ noms de fichiers horodatés |
| 565 | Recherche plein texte dans l'audit | 🆕 « Search audit log… » |

## IA et copilotes (566-580) et R&D (581-600)

| # | Idée | Statut |
|---|------|--------|
| 566 | Résumé d'un transfert volumineux | 🆕 « Summary… » dans la liste des transferts |
| 567 | Suggestion de nettoyage | ✅ estimation de nettoyage par cible |
| 568 | Assistant de configuration du builder | 🆕 bouton « Wizard… » (profils Standard/Discret/Furtif, serveur, autostart) |
| 569 | Explication des commandes dangereuses | ✅ motifs risqués + explications |
| 570 | Rapport de session depuis les commandes | ✅ journal de commandes exportable |
| 571 | Recherche en langage naturel | 🆕 phrases FR/EN traduites en filtres (`os:`, `online:`, `fav:`, `admin:`, `seen:`, `tag:`) avec indice en direct - Windows et dashboard Linux |
| 572 | Regroupement automatique des alertes | ✅ une notification identique par minute avec compteur des similaires |
| 573 | Chatbot de documentation | 🆕 équivalent déterministe : « Help assistant… » (mots-clés sur fiches intégrées) |
| 574 | Suggestion de scripts depuis l'historique | ✅ « History → macro » (rejoue les dernières commandes comme macro) + complétion Tab et snippets |
| 575 | Guidage pas à pas de l'utilisateur distant (OCR) | ➖ pas d'OCR ni de modèle embarqué |
| 576 | Résumé des événements d'un agent | 🆕 bouton « Summary » (par niveau et source) |
| 577 | Assistant de règles pare-feu | ✅ « Add rule… » guidé |
| 578 | Explication BSOD/minidump | ✅ codes bugcheck traduits |
| 579 | Recommandation de qualité selon le débit | ✅ suggestion largeur/qualité/fps |
| 580 | Génération de tests depuis les commandes | ➖ activité de développement |
| 581 | Dashboard dans un navigateur web | ✅ dashboard web HTTPS |
| 582 | Agent Linux/macOS | ✅ Linux (portage dans `Documents\ARGUS\linux`) ; macOS non |
| 583 | Agent embarqué (RPi/IoT) | 🆕 `build.sh` détecte armv6/armv7 et accepte `linux-arm` ; section Raspberry Pi/IoT du README (tables des cibles) |
| 584 | Contrôle vocal | ➖ pas de reconnaissance vocale |
| 585 | Mode cadre photo sur TV | ✅ « Photo frame » |
| 586 | Multi-utilisateurs avec curseurs colorés | 🆕 présence partagée entre onglets d'un même agent (dans le processus du dashboard) |
| 587 | Scénario de formation guidée | 🆕 « Guided tour… » en 8 étapes avec « Show me » |
| 588 | Bot Slack/Teams de commandes | 🆕 bot Slack bidirectionnel aussi dans l'édition Linux (slash command signée : `clients`, `info`, `ping`, `run`) ; Teams reste en alertes webhook |
| 589 | Alertes Telegram | 🆕 push Telegram (`telegramBotToken`, `telegramChatId`) |
| 590 | API REST/WebSocket publique | ✅ API du dashboard web |
| 591 | CLI serveur headless | 🆕 `--headless` (testé : écoute réelle, sans fenêtre) |
| 592 | Stockage S3 des captures | 🆕 upload S3 (SigV4 maison) des enregistrements |
| 593 | Export des sessions vers un object storage | 🆕 « Upload to S3… » depuis le panneau local |
| 594 | Mode avion | ✅ aucune dépendance cloud, tout fonctionne en LAN |
| 595 | Docker compose tout-en-un | 🆕 `linux/packaging/docker` : Dockerfile du serveur Linux + compose (serveur, profil relais rathole) avec volume de données |
| 596 | Agent en conteneur Windows | 🆕 `windows/container/Dockerfile` + README (limites : pas d'écran/entrées) |
| 597 | Dashboard tactile (tablette) | 🆕 règles média tablette/tactile dans les deux dashboards web (cibles ≥ 42 px, anti-zoom iOS, tables scrollables) |
| 598 | War room multi-opérateurs | 🆕 plusieurs onglets sur le même agent avec présence partagée |
| 599 | Serveur haute disponibilité | 🆕 réplication d'état vers un serveur de secours (actif/passif) ; bascule automatique non |
| 600 | Intégration Home Assistant | 🆕 `/api/ha/state` (deux éditions), en-tête `X-Argus-Key` côté Linux, push `haWebhookUrl` à chaque connexion, exemples YAML HA |

## Bilan

- 🆕 ajouté ou étendu pendant le balayage : une quarantaine d'idées (chat, curseur HF, DPI, pan, 2G, horloge, merge, streaming vidéo, zip monté, file de transferts, cross-mount, undo, multi-agents, NFS, SMART, delta logiciel, XLSX, signature de manifeste, Telegram, S3, HA d'état, headless, tour guidé, assistant d'aide…).
- ✅ déjà présent dans le code : la grande majorité des idées restantes.
- ⚠️ partiel / ➖ non applicable : IA et OCR (aucun modèle embarqué), multi-opérateurs inter-processus, services Windows, intégrations externes.
- Suite du balayage (17/12/2026) : points ouverts repris par lots de 5 - #446, #471, #475, #556, #571 puis #583, #588, #595, #597 et #600 : tous traités ci-dessus.
