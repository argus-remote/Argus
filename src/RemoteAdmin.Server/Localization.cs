namespace RemoteAdmin.Server;

/// <summary>
/// Lightweight UI localization: after a form is built, its control tree is walked and
/// every known English text is replaced with the translation of the selected language.
/// </summary>
internal static class Localization
{
    /// <summary>"en" (default) or "fr".</summary>
    public static string Language { get; set; } = "en";

    private static readonly Dictionary<string, string> French = new(StringComparer.Ordinal)
    {
        // main window
        ["Start"] = "Démarrer",
        ["Stop"] = "Arrêter",
        ["Settings…"] = "Paramètres…",
        ["Build client…"] = "Créer un client…",
        ["Theme"] = "Thème",
        ["UPnP port"] = "Port UPnP",
        ["Filter"] = "Filtrer",
        ["Group by tag"] = "Grouper par tag",
        ["Open"] = "Ouvrir",
        ["Disconnect"] = "Déconnecter",
        ["Remove"] = "Retirer",
        ["Uninstall…"] = "Désinstaller…",
        ["Copy address"] = "Copier l'adresse",
        ["Export CSV"] = "Exporter CSV",
        ["Export log"] = "Exporter le journal",
        ["Server stopped"] = "Serveur arrêté",
        ["Clients"] = "Clients",
        // columns
        ["Machine"] = "Machine",
        ["User"] = "Utilisateur",
        ["Address"] = "Adresse",
        ["OS"] = "OS",
        ["Version"] = "Version",
        ["Admin"] = "Admin",
        ["Connected"] = "Connecté",
        ["Tag"] = "Tag",
        ["Note"] = "Note",
        // context menus
        ["Open dashboard"] = "Ouvrir le dashboard",
        ["Open in a new tab (multi-operator)…"] = "Ouvrir dans un nouvel onglet (multi-opérateur)…",
        ["Open in a new window (same session)…"] = "Ouvrir dans une nouvelle fenêtre (même session)…",
        ["Open this tab in a new window"] = "Ouvrir cet onglet dans une nouvelle fenêtre",
        ["Close dashboard tab"] = "Fermer l'onglet dashboard",
        ["Remove from list"] = "Retirer de la liste",
        ["Uninstall client from target…"] = "Désinstaller le client de la cible…",
        ["Update agent…"] = "Mettre à jour l'agent…",
        ["Edit tag / note…"] = "Modifier tag / note…",
        ["Pin tab"] = "Épingler l'onglet",
        ["Move left"] = "Déplacer à gauche",
        ["Move right"] = "Déplacer à droite",
        ["Detach tab"] = "Détacher l'onglet (nouvelle fenêtre)",
        ["Duplicate tab"] = "Dupliquer l'onglet",
        ["Close other tabs"] = "Fermer les autres onglets",
        ["Reopen closed tab"] = "Rouvrir l'onglet fermé",
        ["Close tab"] = "Fermer l'onglet",
        ["Exit"] = "Quitter",
        // settings
        ["Server settings"] = "Paramètres du serveur",
        ["Listening port"] = "Port d'écoute",
        ["WebSocket port (0 = off)"] = "Port WebSocket (0 = désactivé)",
        ["Pre-shared key (leave empty to disable)"] = "Clé pré-partagée (vide = désactivée)",
        ["Generate"] = "Générer",
        ["Start listening automatically when the dashboard opens"] = "Écouter automatiquement à l'ouverture du dashboard",
        ["Open the client dashboard automatically when an agent connects"] = "Ouvrir automatiquement le dashboard client à la connexion",
        ["Start with Windows (shortcut in the Start menu Startup folder)"] = "Démarrer avec Windows (raccourci dans le dossier Démarrage)",
        ["Reject agents whose version differs from the dashboard"] = "Refuser les agents dont la version diffère du dashboard",
        ["TLS certificate"] = "Certificat TLS",
        ["Regenerate certificate…"] = "Regénérer le certificat…",
        ["Authorized client certificates (mTLS)"] = "Certificats clients autorisés (mTLS)",
        ["Revoke"] = "Révoquer",
        ["Validate with the internal CA (client-ca.pfx) instead of this list"] = "Valider avec la CA interne (client-ca.pfx) au lieu de cette liste",
        ["Dashboard password (empty = keep current)"] = "Mot de passe du dashboard (vide = inchangé)",
        ["Remove password"] = "Supprimer le mot de passe",
        ["OK"] = "OK",
        ["Cancel"] = "Annuler",
        ["Language"] = "Langue",
        // command palette
        ["Command palette"] = "Palette de commandes",
        ["Type a command…"] = "Tape une commande…",
        // client tabs
        ["Desktop"] = "Bureau",
        ["Files"] = "Fichiers",
        ["Processes"] = "Processus",
        ["Services"] = "Services",
        ["Startup"] = "Démarrage",
        ["Software"] = "Logiciels",
        ["Shell"] = "Terminal",
        ["Registry"] = "Registre",
        ["Network"] = "Réseau",
        ["System"] = "Système",
        ["Admin"] = "Admin",
        // tabs and toolbars
        ["Add host"] = "Ajouter un hôte",
        ["Apply priority"] = "Appliquer la priorité",
        ["Auto refresh"] = "Rafraîchissement auto",
        ["Back"] = "Retour",
        ["Build client"] = "Créer le client",
        ["Clear"] = "Effacer",
        ["Clear output"] = "Effacer la sortie",
        ["Client builder"] = "Créateur de client",
        ["Close"] = "Fermer",
        ["Command"] = "Commande",
        ["Company"] = "Société",
        ["Control active - keyboard and mouse are forwarded"] = "Contrôle actif - clavier et souris transmis",
        ["Copy"] = "Copier",
        ["Copy info"] = "Copier les infos",
        ["Data"] = "Données",
        ["Delete"] = "Supprimer",
        ["Delete entry"] = "Supprimer l'entrée",
        ["Delete key"] = "Supprimer la clé",
        ["Delete value"] = "Supprimer la valeur",
        ["Display name"] = "Nom affiché",
        ["Down"] = "Bas",
        ["Download"] = "Télécharger",
        ["Edit"] = "Éditer",
        ["Edit value"] = "Éditer la valeur",
        ["End process"] = "Fin du processus",
        ["End tree"] = "Fin de l'arbre",
        ["Enforce a single instance"] = "Instance unique",
        ["Entries"] = "Entrées",
        ["Event log"] = "Journal d'événements",
        ["Export"] = "Exporter",
        ["Filter installed software…"] = "Filtrer les logiciels…",
        ["Filter rules…"] = "Filtrer les règles…",
        ["Filter…"] = "Filtrer…",
        ["Find"] = "Chercher",
        ["Go"] = "Aller",
        ["Host or IP (e.g. 8.8.8.8)"] = "Hôte ou IP (ex. 8.8.8.8)",
        ["Installed"] = "Installé",
        ["Limit"] = "Limite",
        ["Load"] = "Charger",
        ["Loading…"] = "Chargement…",
        ["Local users"] = "Utilisateurs locaux",
        ["Location"] = "Emplacement",
        ["Lock"] = "Verrouiller",
        ["Log"] = "Journal",
        ["Log off"] = "Déconnexion",
        ["Memory"] = "Mémoire",
        ["Message"] = "Message",
        ["Monitor"] = "Moniteur",
        ["Name"] = "Nom",
        ["New file"] = "Nouveau fichier",
        ["New folder"] = "Nouveau dossier",
        ["New key"] = "Nouvelle clé",
        ["New value"] = "Nouvelle valeur",
        ["Not found"] = "Introuvable",
        ["Not streaming"] = "Pas de streaming",
        ["Open containing folder"] = "Ouvrir le dossier contenant",
        ["Open the remote folder first."] = "Ouvre d'abord le dossier distant.",
        ["Path"] = "Chemin",
        ["Pause"] = "Pause",
        ["Paused"] = "En pause",
        ["Priority"] = "Priorité",
        ["Process"] = "Processus",
        ["Publisher"] = "Éditeur",
        ["Quality"] = "Qualité",
        ["Random mutex"] = "Mutex aléatoire",
        ["Refresh"] = "Rafraîchir",
        ["Refresh from remote"] = "Rafraîchir depuis la cible",
        ["Reload"] = "Recharger",
        ["Remote"] = "Distant",
        ["Remote clipboard"] = "Presse-papiers distant",
        ["Rename"] = "Renommer",
        ["Resolve"] = "Résoudre",
        ["Restart"] = "Redémarrer",
        ["Resume"] = "Reprendre",
        ["Rules"] = "Règles",
        ["Run"] = "Exécuter",
        ["Save"] = "Enregistrer",
        ["Save profile"] = "Enregistrer le profil",
        ["Save screenshot"] = "Enregistrer la capture",
        ["Save snippet"] = "Enregistrer le snippet",
        ["Scheduled tasks"] = "Tâches planifiées",
        ["Script editor"] = "Éditeur de script",
        ["Search all tabs…"] = "Rechercher dans les onglets…",
        ["Send"] = "Envoyer",
        ["Send a message"] = "Envoyer un message",
        ["Send keys"] = "Envoyer les touches",
        ["Send to remote"] = "Envoyer à la cible",
        ["Send to shell"] = "Envoyer au shell",
        ["Set startup"] = "Définir le démarrage",
        ["Shell not running"] = "Shell non démarré",
        ["Shut down"] = "Éteindre",
        ["Start a shell first"] = "Démarre d'abord un shell",
        ["Start a shell first."] = "Démarre d'abord un shell.",
        ["Start SOCKS5"] = "Démarrer SOCKS5",
        ["Started"] = "Démarré",
        ["State"] = "État",
        ["Status"] = "Statut",
        ["Stop SOCKS5"] = "Arrêter SOCKS5",
        ["Suspend"] = "Suspendre",
        ["Sync clipboard"] = "Synchroniser le presse-papiers",
        ["Sync folder"] = "Synchroniser le dossier",
        ["Take control"] = "Prendre le contrôle",
        ["Take ownership"] = "Devenir propriétaire",
        ["Test port"] = "Tester le port",
        ["The search may take a minute."] = "La recherche peut prendre une minute.",
        ["Title"] = "Titre",
        ["Touch mode"] = "Mode tactile",
        ["Trace"] = "Tracer",
        ["Tree"] = "Arbre",
        ["Type"] = "Type",
        ["Up"] = "Haut",
        ["Upload"] = "Envoyer",
        ["Upload folder"] = "Envoyer un dossier",
        ["User Application Data (Local)"] = "Données d'application (Local)",
        ["User Application Data (Roaming)"] = "Données d'application (Roaming)",
        ["View"] = "Vue",
        ["View only - click Take control to send input"] = "Lecture seule - clique Prendre le contrôle pour envoyer des entrées",
        ["Width"] = "Largeur",
        ["Window title"] = "Titre de la fenêtre",
        ["PTT (hold Space)"] = "PTT (maintenir Espace)",
        ["RDP enabled"] = "RDP activé",
        ["Keepalive (restarts the client if it stops, background)"] = "Keepalive (relance le client, arrière-plan)",
        ["Run client when the computer starts"] = "Lancer le client au démarrage",
        ["Set executable attributes to hidden"] = "Cacher l'exécutable (attribut)",
        ["Set folder attributes to hidden"] = "Cacher le dossier (attribut)",
        ["RemoteAdmin Server"] = "Serveur RemoteAdmin",
        ["Shell"] = "Terminal",
        ["Ping"] = "Ping",
        ["Port"] = "Port",
        ["Proto"] = "Proto",
        // complement
        ["2FA secret (TOTP)"] = "Secret 2FA (TOTP)",
        ["A new certificate will be generated when you press OK."] = "Un nouveau certificat sera généré en cliquant sur OK.",
        ["Add / update"] = "Ajouter / mettre à jour",
        ["Allow again"] = "Réautoriser",
        ["Annotate"] = "Annoter",
        ["Audio devices"] = "Périphériques audio",
        ["Audio test"] = "Test audio",
        ["Auto refresh (s)"] = "Rafraîchissement auto (s)",
        ["Auto-lower > 50 %"] = "Abaisser si > 50 %",
        ["Auto-scroll"] = "Défilement auto",
        ["Backup codes"] = "Codes de secours",
        ["Browse…"] = "Parcourir…",
        ["Cancel shutdown"] = "Annuler l'extinction",
        ["cancelled"] = "annulé",
        ["cancelling…"] = "annulation…",
        ["Choose…"] = "Choisir…",
        ["Click the field, then press the new shortcut."] = "Clique le champ puis appuie sur le nouveau raccourci.",
        ["Close shell"] = "Fermer le shell",
        ["Color"] = "Couleur",
        ["Compact UI"] = "Interface compacte",
        ["Compress"] = "Compresser",
        ["Create…"] = "Créer…",
        ["Delete env var…"] = "Supprimer var env…",
        ["Details…"] = "Détails…",
        ["Disconnected"] = "Déconnecté",
        ["Disk %"] = "Disque %",
        ["Disk usage"] = "Espace disque",
        ["done"] = "terminé",
        ["Dry run (validate and show the plan, write nothing)"] = "Simulation (valide et affiche, sans écrire)",
        ["Edit env var…"] = "Modifier var env…",
        ["Editor…"] = "Éditeur…",
        ["Environment…"] = "Environnement…",
        ["error"] = "erreur",
        ["Errors (24 h)"] = "Erreurs (24 h)",
        ["Favorite"] = "Favori",
        ["File attributes"] = "Attributs du fichier",
        ["Filter action or details…"] = "Filtrer action ou détails…",
        ["Filter devices…"] = "Filtrer les périphériques…",
        ["Find in files…"] = "Chercher dans les fichiers…",
        ["Follow the Windows theme"] = "Suivre le thème Windows",
        ["Forward"] = "Suivant",
        ["Hidden"] = "Caché",
        ["History"] = "Historique",
        ["Honeypot port (0 = off)"] = "Port honeypot (0 = désactivé)",
        ["Hosts file"] = "Fichier hosts",
        ["Include the version in the archive name"] = "Inclure la version dans le nom de l'archive",
        ["IP config"] = "Config IP",
        ["Key"] = "Clé",
        ["Key combos"] = "Combos de touches",
        ["Keyboard shortcuts"] = "Raccourcis clavier",
        ["Keys (vk, comma separated)"] = "Touches (vk, séparées par des virgules)",
        ["License"] = "Licence",
        ["Limits…"] = "Limites…",
        ["Log off session…"] = "Déconnecter la session…",
        ["Macro replayed."] = "Macro rejouée.",
        ["Memory…"] = "Mémoire…",
        ["Message…"] = "Message…",
        ["Microphone (input)"] = "Micro (entrée)",
        ["Modules…"] = "Modules…",
        ["Mute"] = "Muet",
        ["New shell"] = "Nouveau shell",
        ["Next ▶"] = "Suivant ▶",
        ["Normalize"] = "Normaliser",
        ["Open after"] = "Ouvrir après",
        ["Open folder"] = "Ouvrir le dossier",
        ["Output copied"] = "Sortie copiée",
        ["Password policy…"] = "Politique de mots de passe…",
        ["Paused (tab hidden)"] = "En pause (onglet masqué)",
        ["Playback stopped on target."] = "Lecture arrêtée sur la cible.",
        ["Read-only"] = "Lecture seule",
        ["Read-only mode (block destructive actions)"] = "Mode lecture seule (bloque les actions destructives)",
        ["Rec audio"] = "Enr. audio",
        ["Refresh all"] = "Tout rafraîchir",
        ["Remove 2FA"] = "Retirer la 2FA",
        ["Renew DHCP / DNS"] = "Renouveler DHCP / DNS",
        ["Restart at…"] = "Redémarrer à…",
        ["Run as administrator (UAC)"] = "Exécuter en administrateur (UAC)",
        ["Run as job"] = "Lancer en tâche de fond",
        ["Run as…"] = "Exécuter en tant que…",
        ["Run key"] = "Clé Run",
        ["Running…"] = "En cours…",
        ["Saved."] = "Enregistré.",
        ["Saving…"] = "Enregistrement…",
        ["Screens"] = "Écrans",
        ["Search all…"] = "Tout chercher…",
        ["Searching…"] = "Recherche…",
        ["Share history"] = "Partager l'historique",
        ["Shutdown at…"] = "Éteindre à…",
        ["SOCKS5 stopped"] = "SOCKS5 arrêté",
        ["Start server"] = "Démarrer le serveur",
        ["Startup folder"] = "Dossier Démarrage",
        ["Stop audio"] = "Arrêter l'audio",
        ["Stop server"] = "Arrêter le serveur",
        ["Stop WebDAV"] = "Arrêter WebDAV",
        ["System sound (output to listen to)"] = "Son système (sortie à écouter)",
        ["Tabs"] = "Onglets",
        ["Temp code"] = "Code temporaire",
        ["Test"] = "Tester",
        ["TLS 1.3 only"] = "TLS 1.3 uniquement",
        ["Unlock"] = "Déverrouiller",
        ["Upload →"] = "Envoyer →",
        ["Verbose publish log"] = "Journal de publication détaillé",
        ["Verify output"] = "Vérifier la sortie",
        ["Wait for network before start"] = "Attendre le réseau avant démarrage",
        ["Watchdog"] = "Watchdog",
        ["WebDAV stopped."] = "WebDAV arrêté."
    };

    /// <summary>Exact match first, then the text without its leading symbol/emoji ("⚙ Settings…" -> "Settings…").</summary>
    private static bool TryTranslate(string text, out string translated)
    {
        if (French.TryGetValue(text, out translated!))
        {
            return true;
        }

        var index = 0;
        while (index < text.Length && !char.IsLetterOrDigit(text[index]))
        {
            index++;
        }

        if (index > 0 && French.TryGetValue(text[index..], out translated!))
        {
            return true;
        }

        translated = text;
        return false;
    }

    /// <summary>Translates a form's control tree in place (English source texts).</summary>
    public static void Translate(Control root)
    {
        if (Language != "fr")
        {
            return;
        }

        if (root is Form form && TryTranslate(form.Text, out var formText))
        {
            form.Text = formText;
        }

        TranslateChildren(root);
    }

    private static void TranslateChildren(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (TryTranslate(child.Text, out var translated))
            {
                child.Text = translated;
            }

            switch (child)
            {
                case ListView list:
                    foreach (ColumnHeader column in list.Columns)
                    {
                        if (TryTranslate(column.Text, out var header))
                        {
                            column.Text = header;
                        }
                    }

                    break;

                case DataGridView grid:
                    foreach (DataGridViewColumn column in grid.Columns)
                    {
                        if (TryTranslate(column.HeaderText, out var header))
                        {
                            column.HeaderText = header;
                        }
                    }

                    break;
            }

            if (child.ContextMenuStrip is { } menu)
            {
                TranslateMenu(menu.Items);
            }

            TranslateChildren(child);
        }
    }

    private static void TranslateMenu(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            if (TryTranslate(item.Text ?? "", out var translated))
            {
                item.Text = translated;
            }

            if (item is ToolStripDropDownItem dropDown)
            {
                TranslateMenu(dropDown.DropDownItems);
            }
        }
    }
}
