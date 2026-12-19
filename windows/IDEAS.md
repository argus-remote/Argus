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

---

# 250 idees supplementaires (inventees)

Analyse du code (agent, serveur, protocole, builder, relais) puis propositions nouvelles,
sans doublon avec les 100 precedentes. Numerotation continue : 101-350.

## Securite et identite (101-125)
101. Cle privee de l'agent stockee dans le TPM (CNG) au lieu d'un PFX sur disque
102. Enrolement par jeton a usage unique (l'agent s'enregistre sans PSK partagee)
103. Verrouillage materiel : lier un agent a son TPM/SMBIOS et refuser un clone sur une autre machine
104. Re-authentification TOTP avant toute commande sensible (comptes, pare-feu, kernel)
105. Approbation a deux operateurs (four-eyes) pour les actions destructrices
106. Horodatage RFC3161 externe de la chaine d'audit (ancrage Merkle)
107. Export SIEM au format OCSF/ECS en plus du syslog CEF
108. HMAC par message de controle (defense en profondeur si TLS est casse)
109. Detection d'anomalies comportementales par agent (commandes inhabituelles)
110. Politique par agent : allow-list de commandes (pas de shell sur les serveurs de prod)
111. Mode quarantaine : agent connecte mais limite au diagnostic
112. Watermark operateur dans chaque capture (visible ou steganographique)
113. Chiffrement au repos des captures et enregistrements
114. "Panic wipe" : effacer les artefacts locaux du dashboard a la demande
115. Rotation automatique des certificats mTLS avec periode de grace
116. Politique horaire : fenetres d'autorisation par agent ou par role
117. SSO OIDC en option pour le dashboard
118. Passkeys/WebAuthn en plus du mot de passe local
119. Derivation de la master key par Argon2id + sel materiel
120. Journal inviolable cote agent (ring buffer signe) meme hors-ligne
121. Mode kiosque : un poste dashboard limite a un tag d'agents
122. Numeros de sequence anti-replay au niveau commande
123. Limite de debit par commande et par operateur
124. Handshake post-quantique hybride (X25519 + ML-KEM)
125. Agents honeypot qui alertent en cas d'utilisation inattendue

## Transport et reseau (126-145)
126. QoS applicatif : prioriser input > audio > video > fichiers sur le meme socket
127. FEC Reed-Solomon sur les frames video (transports UDP/QUIC)
128. Heartbeat adaptatif selon la stabilite du reseau
129. Choix de l'adresse ou du relais par latence mesuree
130. Transport de secours par tunnel DNS pour les reseaux qui bloquent tout le reste
131. Compression video par dictionnaire partage pour les captures statiques
132. Cache de reference cote serveur pour resynchroniser un delta JPEG perdu
133. Pipeline socket zero-copy sur le relais
134. Plafond de bande passante global du serveur (toutes sessions confondues)
135. Priorite de reconnexion pour les agents critiques (tags)
136. Relais aveugle : le relais ne detient jamais les cles (chiffrement bout-en-bout)
137. Bitrate Opus adaptatif selon le RTT
138. MTU discovery + fragmentation applicative pour les tunnels
139. Port forwarding TCP generique local->distant sur le canal binaire
140. Agent expose comme proxy HTTP CONNECT pour les outils du dashboard
141. Keepalive agressif configurable par agent pour les NAT courts
142. Choix de l'interface reseau et du DNS par agent
143. Relais en cluster avec election de leader et failover
144. Transfert direct agent-a-agent (sans disque intermediaire du dashboard)
145. Discovery en anneau pour les gros parcs (sans scan de ports)

## Bureau, video et audio (146-170)
146. Echelle de codecs AV1 > HEVC > H264 > JPEG selon les MFT disponibles
147. Capture par fenetre (choisir une application) avec suivi de la fenetre
148. Regions de capture nommees et reutilisables
149. Mode 60 fps avec frame pacing adaptatif
150. Profils ICC pour une capture couleur fidele
151. Mode 4:4:4 pour le texte net quand le MFT le permet
152. Region d'interet : qualite maximale autour du curseur, le reste compresse
153. Mosaique multi-ecrans encodee en un seul flux composite
154. Ecran virtuel pour les machines headless
155. Scan codes hardware au lieu des VK (jeux, claviers exotiques)
156. Multi-touch avec pinch/zoom decode cote agent
157. Presse-papiers riche (texte formate et images)
158. Redirection des imprimantes locales vers la cible
159. Redirection des peripheriques audio USB
160. Mode assistance : curseur partage entre operateur et utilisateur
161. Enregistrement avec audio mixe (systeme + micro) et chapitres
162. Replay DVR des 30 dernieres secondes de la session
163. Detection de mouvement : pas d'envoi si rien ne change, horloge codec preservee
164. Rate control VBR qualite constante au lieu de CBR
165. Transcription en direct de la session (Whisper local optionnel)
166. Annotations normalisees qui suivent les redimensionnements
167. Laser synchronise entre plusieurs operateurs
168. Curseur agrandi / surlignage pour les demonstrations
169. Capture HDR + tone mapping vers SDR
170. Suppression de bruit IA du micro et preservation de la stereo

## Fichiers et donnees (171-190)
171. Recherche full-text distante indexee (USN journal, style Everything)
172. Fusion de dossiers 3-way avec merge visuel
173. Snapshots copy-on-write avant ecriture (undo par fichier)
174. Chiffrement de fichiers a la volee (AES-GCM) avec cle par agent
175. Transfert UDP des gros fichiers sur WAN
176. Compression adaptative selon le type de fichier
177. Hash BLAKE3 en plus de SHA-256
178. File de transferts persistante qui survit au redemarrage
179. Limite de bande passante par transfert
180. Synchronisation bidirectionnelle avec resolution de conflits
181. Dossier distant monte comme lecteur (via le WebDAV existant ou un minifilter signe)
182. Recherche de doublons par hash
183. Quotas et statistiques d'usage par agent
184. Copie des fichiers verrouilles via VSS
185. Extraction des metadonnees (EXIF, infos PDF, version PE)
186. Conversion d'images et de videos en lot
187. Fan-out d'un fichier vers N agents
188. Comparaison de hash local/distant avant upload
189. Corbeille distante consultable et restaurable
190. Lien de partage temporaire via le relais

## Processus et systeme (191-210)
191. Sparkline CPU/RAM temps reel par processus
192. Limitation CPU via job object (pas seulement la priorite)
193. Detection de processus masques / rootkit (liste bas niveau vs Task Manager)
194. Reputation locale par hash (cache de signatures)
195. Terminer un processus protege (SeDebugPrivilege) avec confirmation
196. Detection et nettoyage des processus orphelins (parent disparu)
197. Appliquer un job limit a un arbre de processus deja demarre
198. Watchdog par service (redemarrage auto si crash)
199. Maintenance planifiee (defrag, nettoyage) depuis le dashboard
200. Gestionnaire de sessions (console/RDP) avec lock/logoff
201. Veille ou hibernation programmee
202. Activer/desactiver une carte reseau ou un GPU
203. Rapport batterie par machine
204. Verrous de registre ouverts
205. Badge "redemarrage requis" (Windows Update)
206. Rollback d'un point de restauration en un clic avec diff des fichiers
207. I/O disque par processus
208. Diagnostic des privileges dangereux (SeImpersonate, SeAssignPrimaryToken...)
209. Rapport "pourquoi c'est lent" (top CPU/RAM/disk/net en une vue)
210. Historique des crashs/BSOD et des minidumps

## Admin, registre et materiel (211-230)
211. Editeur complet de taches planifiees (triggers, conditions, actions)
212. Gestion des certificats de la machine (magasins, expiration, import/export)
213. GPO locales et strategie effectivement appliquee
214. Delta d'inventaire logiciel entre deux scans
215. Detection des produits en fin de vie (Windows et applicatifs)
216. Hotfix avec CVE connues (mapping hors-ligne)
217. Gestion des partages SMB (creation, permissions, sessions)
218. Sessions SMB ouvertes et fichiers accedes
219. Audit de securite rapide (UAC, SMBv1, Defender, RDP expose...)
220. Statut Defender, scan rapide et lecture des exclusions
221. Gestion des polices installees
222. Associations de fichiers
223. Editeur de menu demarrer / raccourcis
224. Sauvegarde et restauration des pilotes tiers
225. Rapport materiel detaille (RAM par barrette, slots, disques NVMe)
226. Sauvegarde des profils Wi-Fi et de leurs cles
227. Storage Spaces / RAID
228. Nettoyage intelligent avec estimation de l'espace gagne
229. Planificateur de maintenance de parc (actions de masse)
230. Snapshot de configuration avant modification + rollback admin

## Shell et automatisation (231-250)
231. Runbooks parametres executes sur N agents
232. Auto-completion contextuelle des chemins distants
233. Execution de scripts signes avec politique
234. Planification de scripts (cron cote serveur)
235. Bibliotheque de scripts partagee et versionnee entre operateurs
236. Diff de sortie avant/apres une modification
237. Enregistrement asciinema (.cast) rejouable
238. Shell collaboratif pour deux operateurs
239. Interception et validation des commandes dangereuses
240. Variables d'environnement injectables par session
241. Detection d'encodage des sorties (UTF-8, OEM, UTF-16)
242. Tail et recherche sur les sorties longues
243. Multi-execution parallele avec grille de resultats
244. Templates de scripts avec validation de parametres
245. Bootstrap Git (clone d'un depot puis execution d'un script)
246. Mode interactif avec stdin reel
247. Profils shell par agent (env, repertoire, alias)
248. Analyse statique avant execution (risky command detector)
249. One-liners avec dry-run et garde-fou
250. Historique de commandes correle aux resultats

## Dashboard et UX (251-270)
251. Theme sombre/clair automatique selon l'heure
252. Score de sante par agent (CPU, disque, RAM, MAJ, securite)
253. Timeline d'activite par agent
254. Mode focus : masquer tout sauf la session active
255. Historique de navigation (back/forward entre onglets et pages)
256. Favoris de pages et d'actions par operateur
257. Detachement d'onglets en fenetres flottantes (multi-ecran)
258. Layouts sauvegardables (fenetres, onglets, tailles)
259. Mode presentation (grands ecrans, menus masques)
260. Graphiques temps reel du parc (CPU/RAM/reseau)
261. Carte geographique du deploiement
262. Heatmap des connexions par heure
263. Toasts Windows natifs + centre de notifications
264. Undo/redo des actions admin
265. Indicateur de latence et de qualite par agent
266. Vue compare cote a cote de deux agents
267. Themes exportables/importables
268. Barre d'etat globale (agents connects, transferts, CPU serveur)
269. Recherche floue dans toutes les listes
270. Accessibilite : navigation clavier complete, contrastes, taille de police

## Flotte et multi-agents (271-290)
271. Politiques de groupe par tag (style Intune)
272. Inventaire centralise interrogeable (SQL) avec requetes sauvegardees
273. Alertes conditionnelles ("si disque < 10 Go alors notifier")
274. Dashboard de capacite du parc
275. Deploiement de paquets MSI/EXE en masse avec statut par machine
276. Conformite par agent (antivirus, MAJ, pare-feu) avec score
277. Etiquetage automatique (OS, portable/desktop/serveur)
278. Groupes dynamiques par requete (ex : tous les Windows 10)
279. Rotation de la cle de chiffrement de la flotte
280. Fan-out de commandes avec collecte des sorties
281. Fenetres de maintenance planifiees
282. Top problemes du parc en un coup d'oeil
283. Clonage de configuration d'agent
284. Transfert d'agent d'un serveur a un autre (export/import)
285. Contact/proprietaire par machine
286. SLA : alerte si un agent critique disparait
287. Historique des versions d'agent par machine
288. Deploiement canari (1 agent, verification, puis tous)
289. Snapshot d'etat avant operation (config, services, registre)
290. File de commandes differees jusqu'a la reconnexion de l'agent

## Builder, deploiement et mises a jour (291-305)
291. Generateur de configuration QR/JSON pour un deploiement rapide
292. Bundles auto-extractibles pre-configures
293. Deploiement par GPO (.msi + script)
294. Templates Intune/SCCM
295. Agent portable one-file sans installation
296. Multi-architecture x64/arm64
297. Reduction de taille (trimming/AOT)
298. Telemetrie des versions deployees
299. Double signature (agent + serveur) avec timestamp
300. Builds reproductibles
301. Installateur localise
302. Desinstallation propre et complete (registre, taches, fichiers)
303. Auto-reparation de l'installation (fichier manquant -> redeploiement)
304. MAJ differentielle (patch delta au lieu du binaire complet)
305. Rollout etage avec health check et rollback automatique

## Audit, rapports et observabilite (306-315)
306. Requetes SQL en lecture sur l'audit log avec graphiques
307. Rapport quotidien/hebdomadaire automatique (export SMTP)
308. Correlation inter-agents (meme commande sur N machines)
309. Retention configurable + archivage compresse
310. Redaction des donnees sensibles dans les logs
311. Replay d'une session admin depuis le log
312. Import des logs Windows dans la timeline commune
313. Alertes sur patterns (ex : 5 echecs de login en 1 minute)
314. Export OpenTelemetry
315. Statistiques d'usage (commandes les plus utilisees, temps par tache)

## IA et copilotes (316-330)
316. Assistant en langage naturel qui propose l'outil ou la commande adaptee
317. Resume automatique d'une session longue
318. Analyse des logs/erreurs avec suggestion de correction
319. Generation de scripts PowerShell a partir d'une description, avec dry-run
320. Detection d'anomalies de securite assistee
321. Traduction des erreurs systeme en langage clair
322. OCR des captures pour rechercher du texte a distance
323. Recherche semantique dans les fichiers distants (embeddings locaux)
324. Aide contextuelle sur chaque page
325. Prediction des pannes (disque plein dans X jours selon la courbe)
326. Classification automatique des notes et tickets
327. Resume materiel/logiciel d'un agent
328. Assistant de tri de fichiers (suggere ou deplacer quoi)
329. Rapport de fin de session genere automatiquement
330. Mode copilote qui observe et suggere la prochaine commande

## R&D et idees folles (331-350)
331. Time machine de session : scrubber video + actions rejouees
332. Rejeu deterministe d'une session (macro)
333. Essaim cooperatif : un fichier se propage de machine en machine
334. Regles d'automatisation locales sur l'agent ("si X alors Y")
335. Marketplace d'outils signes par la communaute
336. Vue 3D du parc (une "ville" de machines)
337. Chat bidirectionnel operateur <-> utilisateur distant
338. Assistance inversee (l'utilisateur montre a l'operateur)
339. Jumeau numerique : tester une action sur une copie avant de l'appliquer
340. Sandbox d'execution dans une VM clonee de l'agent
341. Diffusion d'ecran a plusieurs spectateurs (webinaire)
342. Mur de 100 ecrans avec audio selectionnable
343. Client mobile Android/iOS (viewer)
344. SDK de plugins pour etendre les commandes
345. Mode mesh : agent + serveur + relais en un binaire auto-configurable
346. Controle gestuel de la souris distante par webcam
347. Interface AR/VR du parc
348. Detection de phishing par OCR des pages ouvertes
349. Traduction live pendant l'assistance
350. Session ephemere "zero trust" avec expiration automatique

## Top 10 des 250
1. Relais aveugle bout-en-bout (#136)
2. Politiques de groupe par tag (#271)
3. Time machine de session (#331)
4. Jeton d'enrolement a usage unique (#102)
5. Marketplace d'outils signes (#335)
6. Detection de processus masques (#193)
7. File de commandes differees jusqu'a la reconnexion (#290)
8. Canari de deploiement avec rollback auto (#305)
9. Region d'interet sur le flux video (#152)
10. Transcription en direct (#165)

---

# 250 nouvelles idees (351-600)

Deuxieme vague, sans doublon avec les 350 precedentes. Numerotation continue.

## Securite et identite (351-375)
351. Geofencing par plage IP autorisee (refuser une connexion hors CIDR attendu)
352. Cle de session ephemere par connexion (forward secrecy) en plus du certificat
353. Rotation de PSK avec confirmation des deux cotes
354. Politique "binaire signe uniquement" cote serveur
355. Mode air gap : commandes signees hors-ligne pour les reseaux isoles
356. Coffre de secrets par machine (mots de passe admin) chiffre par la master key
357. Gestion des cles SSH des cibles (liste, ajout, retrait)
358. Rotation des mots de passe locaux apres une session admin
359. Journal des commandes de l'operateur (pas seulement de l'agent)
360. Confirmation renforcee : taper le nom de la machine pour les actions irreversibles
361. Detection de double instance de l'agent sur une machine
362. Code d'empreinte de session a comparer entre les deux cotes
363. Chiffrement des fichiers de configuration du builder
364. Anti-debug et anti-injection basiques sur l'agent
365. Validation stricte du schema JSON (rejet des champs inconnus)
366. Limite de taille de payload par commande (anti-DoS)
367. Fuzzing continu du protocole avec corpus persistant
368. Politique de mot de passe pour les comptes crees par l'admin
369. Journal des acces au dashboard (IP, duree, actions)
370. Verrouillage du dashboard a la deconnexion RDP ou a la perte de focus
371. Notification webhook/email a la connexion d'un nouvel agent
372. Mode lecture seule par defaut pour les nouveaux operateurs
373. Chiffrement des exports de configuration et de sauvegarde
374. Inventaire et rotation des cles API stockees
375. Comptes de service a privileges limites pour l'agent

## Transport et reseau (376-395)
376. Multipath : transferts en parallele sur plusieurs adresses
377. Compression delta des trames JSON (etat precedent)
378. Priorite par commande (interactive vs batch)
379. Retransmission applicative sur les transports sans garantie
380. Heartbeat pendant les commandes longues (shell)
381. Timeouts adaptatifs par commande
382. Annulation d'une commande en cours (cancel propage)
383. Backpressure : ralentir l'agent si le dashboard ne consomme pas
384. Tampon audio adaptatif selon la gigue mesuree
385. Transport serie/USB pour les machines sans reseau
386. Transport par repertoire de spool (reseau ultra verrouille)
387. Connexion simultanee a plusieurs serveurs (multi-tenant)
388. Graphe temps reel de la bande passante par canal
389. QoS par agent : limites individuelles et globale
390. Reprise de session sans perte (commandes en cours restaurees)
391. Detection de trous de sequence et resynchronisation
392. Multiplexage de plusieurs clients sur un relais
393. Mesure continue du RTT applicatif par agent
394. Selection automatique du transport selon le reseau
395. Mode "offline first" : stockage local des commandes et resultats

## Bureau, video et audio (396-420)
396. Codec screen-content (HEVC SCC / AV1 intra) optimise pour le texte
397. Encodage par tuiles avec mise a jour partielle
398. Qualite adaptative par region (texte net, fond lisse)
399. Mode webinar 4K
400. Plusieurs fenetres composees dans une meme scene
401. Curseur dessine cote client en overlay (hors video)
402. Synchronisation son/image avec compensation de latence
403. Masquage automatique du son quand la cible n'a pas de micro
404. Presence "quelqu'un regarde" affichee sur la machine cible
405. Demande de controle avec approbation de l'utilisateur distant
406. Chat pendant la session
407. Glisser-deposer inverse (de la cible vers le dashboard)
408. Annotations enregistrees dans l'AVI
409. Historique des annotations par client
410. Mode avant/apres (snapshot)
411. Curseur distant capture a haute frequence, independamment des frames
412. Ajustement exact de la fenetre bureau
413. DPI par moniteur
414. Rotation, zoom et pan du flux
415. Filtre de nettete pour le texte apres decodage
416. Crop automatique des bords noirs
417. Detection du plein ecran (jeu/video) et passage en haute frequence
418. Mode bas debit 2G
419. Mode economie d'energie si batterie faible cote agent
420. Test de latence visuel (horloge animee entre les deux machines)

## Fichiers et donnees (421-440)
421. Explorateur a onglets avec sessions sauvegardees
422. Comparaison de deux fichiers avec merge visuel ligne a ligne
423. Lecture progressive d'une video distante sans telechargement complet
424. Montage d'une archive zip comme dossier
425. Recherche de fichiers par signature binaire
426. Editeur de texte avec coloration par langage
427. Comparaison binaire hexadecimale
428. Copie preservant timestamps et ACL
429. File d'attente avec pause, reprise et priorite
430. Transferts planifies (la nuit)
431. Synchronisation avec exclusions
432. Snapshot et restauration de dossier
433. Recherche avancee (date, taille, attributs)
434. Favoris de fichiers
435. Apercu PDF page par page et video image par image
436. Hachage en streaming pour les gros fichiers
437. Split/join parallele
438. Journal des operations fichiers avec undo
439. Notification de fin de transfert
440. Montage croise d'un dossier entre deux agents

## Processus et systeme (441-460)
441. Arbre des processus deplie par defaut avec recherche
442. Detection des processus qui redemarrent (watchdog)
443. Priorite persistante par nom de processus (regle)
444. Kill par nom (tous les processus d'un nom)
445. Vue des threads avec CPU par thread
446. Detection de fuite memoire (croissance continue)
447. Alerte si un processus critique disparait
448. Services dependants d'un processus
449. Redemarrage en cascade d'un service et de ses dependants
450. Liste des pilotes non signes charges
451. Detection de sections non image (injection)
452. Comparaison de snapshots de processus
453. Historique CPU par processus (graphique)
454. Limite de memoire par job object
455. Affinite CPU/NUMA
456. Priorite I/O
457. Suspendre tous les processus d'un utilisateur
458. Redemarrage "safe" d'un service critique
459. Ressources agregees par session utilisateur
460. Espace cache/workspace par processus

## Admin, registre et materiel (461-480)
461. Diff des variables d'environnement machine vs utilisateur
462. Gestion des raccourcis clavier systeme
463. Taches utilisateur vs machine
464. Defrag/TRIM planifie par disque
465. Statut BitLocker (sans exposer les cles)
466. Etat Secure Boot / TPM
467. Pilotes via Windows Update
468. Inventaire logiciel avec delta des dates d'installation
469. Desinstallation en masse
470. Installation MSI silencieuse en masse
471. Gestion des cles de licence stockees
472. Etat des imprimantes reseau
473. Erreurs materielles (WHEA)
474. Historique SMART et temperatures
475. Etat UPS / batterie CMOS si detecte
476. Inventaire des peripheriques USB connectes
477. Gestion des profils d'alimentation
478. Statut d'activation Windows / KMS
479. Partages NFS / WSL
480. Services tiers et comptes associes

## Shell et automatisation (481-500)
481. Onglets de shell persistants entre reconnexions
482. Split panes
483. Recherche dans l'historique de toutes les sessions
484. Completion basee sur l'historique
485. Alias persistants par agent
486. Fonctions shell sauvegardees
487. Execution planifiee avec resultats archives
488. Sortie JSON affichee en tableau
489. Coloration des logs par niveau
490. Filtre grep integre
491. Mode watch (re-executer toutes les N secondes)
492. Execution multi-agents avec sorties cote a cote
493. Bouton copier la sortie
494. Export HTML de la session
495. Menu contextuel (copier chemin, ouvrir le fichier mentionne)
496. Chemins cliquables dans la sortie
497. Elevation ponctuelle (UAC) pour une seule commande
498. Execution ponctuelle en tant qu'autre utilisateur
499. Historique par agent (pas global)
500. Statistiques de duree par commande

## Dashboard et UX (501-520)
501. Barre d'onglets verticale
502. Vue clients en tableau configurable (colonnes)
503. Tri multi-colonnes
504. Export CSV/JSON de n'importe quelle table
505. Filtre par periode
506. Vue "recemment vus"
507. Latence coloree dans la liste
508. Apercu enrichi au survol d'un agent
509. Notifications mutables par agent
510. Mur d'ecrans en grille configurable
511. Editeur de raccourcis clavier
512. Undo de fermeture d'onglet
513. Restauration de session au demarrage
514. "Fermer les autres onglets"
515. Zoom UI global (DPI)
516. Barre de progression des taches longues
517. Journal d'activite temps reel (console)
518. Couleurs de tag auto-contrastees
519. Export d'une capture de l'application
520. Mode demo avec donnees fictives

## Flotte et multi-agents (521-540)
521. Groupes par OS et version
522. Vue arborescente des clients (site/region/tag)
523. Recherches sauvegardees
524. Comparaison de configuration entre agents
525. Deploiement de script sur un groupe avec resultats
526. Inventaire materiel agrege du parc
527. Alertes par seuil sur les metriques du parc
528. Historique de connexion par agent
529. Notes et tickets par agent avec statut
530. Attribution d'agents a des operateurs
531. Failover manuel d'un agent vers un autre serveur
532. Export d'un rapport de parc (PDF/Excel)
533. Carte de chaleur des versions d'agent
534. Plafond de connexions simultanees par agent
535. Retention des donnees par agent
536. Etiquettes hierarchiques (site/rack/salle)
537. Import CSV d'agents existants
538. Fusion de doublons dans la liste
539. Historique des actions par agent
540. File de mise a jour avec ordre de priorite

## Builder, deploiement et mises a jour (541-555)
541. Installeur avec configuration embarquee chiffree
542. Choix du nom de service et de sa description
543. Icone par client
544. Informations de version editables (fichier de ressource)
545. Priorite de demarrage du service
546. Delai de demarrage aleatoire
547. Ports de secours et adresses multiples
548. Mode "sans service" (tache planifiee)
549. Mode console cachee
550. Compilation durcie (hardening flags)
551. Profils de deploiement dev/prod
552. Empreinte de build (hash) publiee
553. Signature du manifeste de build
554. Auto-mise a jour du builder
555. Export JSON de la configuration pour audit

## Audit, rapports et observabilite (556-565)
556. Rapport PDF par agent
557. Export Excel multi-feuilles
558. Journal des commandes avec temps de reponse
559. Rapport de bande passante par agent/session
560. Rapport des incidents (deconnexions, erreurs)
561. Statistiques par operateur
562. Journal des mises a jour d'agents
563. Rapport de conformite signe
564. Horodatage des exports
565. Recherche plein texte dans l'audit

## IA et copilotes (566-580)
566. Resume d'un transfert de fichiers volumineux
567. Suggestion de nettoyage selon l'usage disque
568. Assistant de configuration du builder
569. Explication en langage clair des commandes dangereuses
570. Generation du rapport de session depuis les commandes executees
571. Recherche en langage naturel dans l'inventaire du parc
572. Regroupement automatique des alertes
573. Chatbot de documentation Argus
574. Suggestion de scripts a partir de l'historique
575. Guidage pas a pas de l'utilisateur distant (OCR + etapes)
576. Resume des evenements d'un agent
577. Assistant de redaction de regles pare-feu
578. Explication d'un BSOD/minidump (code -> cause)
579. Recommandation de qualite selon la bande passante
580. Generation de tests d'integration a partir des commandes

## R&D et idees folles (581-600)
581. Dashboard accessible dans un navigateur web
582. Agent Linux/macOS
583. Agent embarque (Raspberry Pi / IoT)
584. Controle vocal du parc
585. Mode cadre photo des ecrans sur TV
586. Multi-utilisateurs avec curseurs colores
587. Scenario de formation guidee
588. Bot Slack/Teams de commandes
589. Alertes Telegram
590. API REST/WebSocket publique pour automatiser le dashboard
591. CLI serveur headless
592. Stockage S3 des captures
593. Export des sessions vers un object storage
594. Mode avion (serveur sans internet)
595. Docker compose tout-en-un (serveur + relais)
596. Agent en conteneur Windows
597. Dashboard tactile (tablette)
598. Mode "war room" avec plusieurs operateurs sur le meme agent
599. Serveur haute disponibilite (replication de l'etat)
600. Integration Home Assistant pour les agents domestiques

## Securite et identite (601-625)
601. Mode "sudo" : reauthentification (cle + 2FA) avant une action destructive
602. Verrouillage automatique du dashboard apres inactivite
603. Limite de debit du bot Slack
604. Verification de la chaine d'audit au demarrage
605. Confirmations typees pour les actions irreversibles
606. Approbation explicite des nouveaux agents (quarantaine)
607. Masquage des secrets dans le journal d'audit
608. Generation de cle d'acces forte depuis les reglages
609. Bandeau des echecs d'authentification recents
610. Liste blanche reseau des connexions d'agents (CIDR)
611. Indicateur de force de la cle d'acces
612. En-tetes de securite et cookies Secure du dashboard
613. Verification periodique de la chaine d'audit
614. Retention configurable du journal d'audit
615. Mode sudo exige pour desactiver le 2FA
616. Longueur minimale portee a 12 caracteres pour la cle d'acces
617. Refus d'une cle d'acces identique a la PSK des agents
618. Entree d'audit au demarrage du serveur (version, ports)
619. En-tete Permissions-Policy du dashboard
620. Cache-Control no-store sur les reponses API
621. Alerte de nouvelle adresse pour un agent
622. Audit des refus du bot Slack (limite de debit)
623. Export des reglages sans secrets
624. Trace d'audit des connexions refusees par la liste blanche
625. Modele de securite documente (SECURITY.md)

## Transport et reseau (626-645)
626. Masquer l'en-tete Server (Kestrel)
627. Timeouts HTTP contre les clients lents (en-tetes, keep-alive)
628. En-tete X-XSS-Protection: 0 (filtre historique desactive)
629. Cross-Origin-Opener-Policy / Cross-Origin-Resource-Policy
630. X-Permitted-Cross-Domain-Policies: none
631. Plafond de connexions simultanees (Kestrel)
632. Plafond des connexions WebSocket simultanees
633. Debit minimal du corps des requetes (anti-upload lent)
634. Taille maximale des en-tetes HTTP
635. Taille maximale de la ligne de requete
636. Plafond des requetes en attente par agent
637. Plafond de la file des flux WebSocket
638. Trace d'audit des connexions refusees (debit, plafond)
639. Timeout des WebSocket inactifs
640. Rotation des journaux du serveur web
