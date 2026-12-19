# Tutoriel - Relais rathole sur Oracle Cloud pour RemoteAdmin

Ce dossier permet de rendre l'agent RemoteAdmin joignable depuis n'importe ou,
**sans rien installer sur la machine cible** et sans ouvrir de port sur ta box.

```
machine cible (agent) --TCP/TLS--> VPS Oracle :4444 --rathole--> ce PC :4444 (serveur RemoteAdmin)
```

Le trafic de l'agent reste chiffre de bout en bout (TLS avec certificat epingle) :
le VPS ne relaie que des octets TCP et ne peut pas les dechiffrer.

---

## Contenu du dossier

| Fichier | A quoi ca sert |
|---|---|
| `windows\rathole.exe` | client rathole, pour ce PC |
| `linux\rathole` | serveur rathole, pour la VM Oracle |
| `client.toml` | config de ce PC (a remplir : IP du VPS) |
| `server.toml` | config du VPS (token deja genere) |
| `rathole-server.service` | service systemd pour la VM |
| `start-rathole-hidden.vbs` | lance le client en arriere-plan (aucune fenetre) |
| `run-rathole-visible.cmd` | lance le client avec une console (pour debug) |
| `install-autostart.cmd` | demarre le relais automatiquement a l'ouverture de session |
| `remove-autostart.cmd` | retire ce demarrage automatique |

---

## Etape 1 - Creer la VM Oracle Cloud

1. Va sur https://cloud.oracle.com et cree un compte gratuit (une carte bancaire
   est demandee pour verifier l'identite, elle n'est **pas** debitee sur le tier gratuit).
2. Menu **Compute > Instances > Create instance**.
3. Choisis :
   - Image : **Ubuntu 24.04**
   - Shape : **VM.Standard.E2.1.Micro** (AMD, Always Free) ou A1.Flex (ARM, si disponible)
   - Cle SSH : genere-la ou importe la tienne (garde le fichier prive).
4. Cree l'instance, note son **IP publique** (ex. `140.238.x.x`).

---

## Etape 2 - Ouvrir les ports 2333 et 4444

### a) Cote Oracle (Security List)

Networking > Virtual Cloud Networks > ta VCN > Security Lists > Default Security List
> **Add Ingress Rules** :

| Source | Protocole | Port |
|---|---|---|
| 0.0.0.0/0 | TCP | 2333 |
| 0.0.0.0/0 | TCP | 4444 |

### b) Cote VM (pare-feu interne)

Les images Oracle ont des regles iptables en plus. En SSH sur la VM :

```bash
sudo iptables -I INPUT 6 -m state --state NEW -p tcp --dport 2333 -j ACCEPT
sudo iptables -I INPUT 6 -m state --state NEW -p tcp --dport 4444 -j ACCEPT
sudo netfilter-persistent save
```

(si `ufw` est actif a la place : `sudo ufw allow 2333/tcp && sudo ufw allow 4444/tcp`)

---

## Etape 3 - Installer le serveur rathole sur la VM

Depuis ce PC (PowerShell), remplace `IP_VPS` :

```powershell
cd "$env:USERPROFILE\Desktop\rathole-relay"
scp linux\rathole ubuntu@IP_VPS:/tmp/rathole
scp server.toml ubuntu@IP_VPS:/tmp/server.toml
scp rathole-server.service ubuntu@IP_VPS:/tmp/
```

Puis en SSH sur la VM :

```bash
sudo install -m755 /tmp/rathole /usr/local/bin/rathole
sudo mkdir -p /etc/rathole
sudo install -m600 /tmp/server.toml /etc/rathole/server.toml
sudo install -m644 /tmp/rathole-server.service /etc/systemd/system/rathole.service
sudo systemctl daemon-reload
sudo systemctl enable --now rathole
sudo systemctl status rathole
```

Tu dois voir `active (running)`. Sinon : `sudo journalctl -u rathole -n 50`.

---

## Etape 4 - Lancer le relais sur ce PC

1. Ouvre `client.toml` et remplace `IP_DU_VPS` par l'IP publique de la VM :

```toml
[client]
remote_addr = "140.238.x.x:2333"
```

2. Ferme l'ancien relais si besoin, puis lance-le en arriere-plan :

```powershell
wscript "$env:USERPROFILE\Desktop\rathole-relay\start-rathole-hidden.vbs"
```

3. Verifie :

```powershell
Get-Process rathole
```

4. Pour le relancer automatiquement a chaque ouverture de session :
   `install-autostart.cmd` (et `remove-autostart.cmd` pour annuler).

---

## Etape 5 - Configurer les agents

Sur la machine cible, dans `client.json` (dossier RemoteAdmin-Client), mets
l'adresse du VPS en premier hote :

```json
"hosts": [ "IP_VPS:4444", "mon-pc.tailXXXX.ts.net:4444" ]
```

Le client essaie les adresses dans l'ordre et bascule automatiquement.

---

## Etape 6 - Tester

Depuis ce PC, une fois le relais lance :

```powershell
Test-NetConnection IP_VPS -Port 4444
```

Puis depuis Internet (4G d'un telephone, ou https://check-host.net/check-tcp) :
teste `IP_VPS:4444`. Si le port repond, l'agent peut s'y connecter.

---

## Securite (a faire avant d'exposer le relais)

Le port 4444 du VPS sera **public**. Sans PSK, n'importe qui qui trouve ce port
peut tenter de se connecter a l'ecouteur d'agents de RemoteAdmin.

1. Dashboard RemoteAdmin > Parametres > genere une **PSK** (bouton Generate)
   et enregistre.
2. Mets la meme PSK dans `client.json` des machines cibles :

```json
"psk": "ta-cle-ici"
```

3. Redemarre le serveur RemoteAdmin et les agents.

---

## Depannage

| Probleme | Solution |
|---|---|
| `Test-NetConnection` echoue sur 4444 | Ouvre le port dans la Security List **et** dans iptables (etape 2) |
| `rathole` local inactif | `run-rathole-visible.cmd` pour voir l'erreur |
| `systemctl status rathole` en erreur | `journalctl -u rathole -n 50` |
| L'agent se connecte puis echoue au handshake | Verifie la PSK et que le certificat `server.pfx` n'a pas change |
| IP du VPS changee | Reprends l'etape 4 (client.toml) |

## Desinstaller

- PC : `remove-autostart.cmd`, puis arret du processus `rathole`.
- VPS : `sudo systemctl disable --now rathole`, puis supprime `/etc/rathole`
  et `/usr/local/bin/rathole`.
