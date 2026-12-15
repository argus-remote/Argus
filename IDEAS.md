# Argus - 100 idees d'amelioration

Classement par domaine. Le top 10 personnel est en bas.

## Securite et protocole (1-18)
1. Transport HTTP/WebSocket (compatible ngrok)
2. Autorite de certification interne (CA) au lieu d'un auto-signe par agent
3. Revocation d'un agent depuis l'UI (sans editer `server.json`)
4. Rotation de la PSK a chaud
5. Alerte d'expiration des certificats
6. Releases signees (Authenticode) pour l'agent et le serveur
7. Limitation de tentatives par IP sur le handshake
8. Nonce anti-replay dans le Hello
9. Journal d'audit inviolable (append-only)
10. Mot de passe optionnel pour ouvrir le dashboard
11. Roles multi-operateurs (lecture seule / admin)
12. Enregistrement des sessions de bureau a distance
13. Secrets de `client.json` chiffres (DPAPI)
14. Epinglage mutuel : le serveur verifie aussi la version de l'agent
15. Detection de binaire modifie (hash auto-verifie)
16. Mitigations du processus (CFG, DEP, ASLR)
17. Effacement securise des cles en memoire
18. "Kill switch" si le certificat serveur change

## Transport et reseau (19-28)
19. Transport UDP pour la faible latence
20. Support QUIC
21. Proxy inverse SOCKS5
22. Relais multi-sauts
23. Hole punching NAT automatique
24. Assistant de redirection UPnP
25. Limite de bande passante par client
26. Compression Brotli des trames JSON
27. Reconnexion avec backoff + jitter
28. Mode IPv6-only

## Bureau et audio (29-41)
29. Codec video H.264/VP9 au lieu de JPEG
30. Mise a jour differentielle de l'ecran
31. Acceleration materielle du rendu
32. Sync presse-papiers dans la vue bureau
33. Curseur visible en mode multi-ecrans
34. Annulation d'echo audio
35. Controle du volume par flux
36. Codec Opus pour l'audio
37. Push-to-talk
38. Glisser-deposer de fichiers dans la vue bureau
39. Entree tactile/stylet
40. Enregistrement video des sessions
41. Detection automatique du moniteur actif

## Fichiers (42-51)
42. Reprise des transferts interrompus
43. Transferts paralleles
44. Deduplication
45. Synchronisation miroir de dossiers
46. Extraction d'archives (zip/7z)
47. Apercu images/PDF integre
48. Corbeille Windows
49. Verification du checksum apres transfert
50. Edition des ACL/permissions
51. Visualiseur de gros fichiers textes virtualise

## Admin (52-62)
52. Gestion du pare-feu (profils + regles)
53. Liste des pilotes
54. Windows Update (voir, declencher)
55. Gestion des groupes locaux
56. Activer/desactiver le RDP
57. Taches BITS
58. Gestion des imprimantes
59. Gestion des disques (partitions, SMART)
60. Capteurs materiels (temperatures)
61. Gestion WSL
62. Liste Hyper-V / machines virtuelles

## Processus et services (63-70)
63. Vue arborescente des processus
64. Handles/modules d'un processus
65. Lancer un programme sous un autre utilisateur
66. Creation/suppression de services
67. Recherche "quel processus utilise ce fichier"
68. Carte memoire du processus
69. Limites (job objects)
70. Redemarrage planifie d'un service

## Shell et scripts (71-76)
71. Historique persistant entre sessions
72. Bibliotheque de snippets
73. Editeur de script avec coloration syntaxique
74. Jobs en arriere-plan avec capture de sortie
75. Affichage des codes de sortie
76. Rendu des couleurs ANSI

## Dashboard et UX (77-91)
77. Multilingue FR/EN
78. Theme par client
79. Tags et couleurs par machine
80. Recherche globale entre onglets
81. Raccourcis clavier partout
82. Palette de commandes (Ctrl+K)
83. Onglets reordonnables / epinglables
84. Export du journal d'activite
85. Notifications de connexion/deconnexion
86. Vignettes d'ecran dans la liste
87. Regroupement par tag
88. Presets de filtres
89. Badges d'etat (version obsolete, certif qui expire)
90. Notes par client
91. Mise a jour automatique des agents

## Builder et deploiement (92-100)
92. Signature de code de l'agent
93. Manifest personnalise (UAC, DPI)
94. Profils multiples dans le builder
95. Installateur MSI
96. Paquet Chocolatey/Winget
97. Bundle hors-ligne des dependances
98. Image Docker pour le relais
99. Installeur silencieux en un clic (MSI + pre-config)
100. Rollback vers la version precedente de l'agent

## Top 10
1. Transport WebSocket (#1)
2. Revocation UI (#3)
3. H.264 (#29)
4. Reprise des transferts (#42)
5. Pare-feu (#52)
6. Palette de commandes (#82)
7. Auto-update des agents (#91)
8. Signature des releases (#6)
9. Opus (#36)
10. Roles multi-operateurs (#11)
