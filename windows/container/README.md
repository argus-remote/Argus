# Agent Argus en conteneur Windows

Exécute l'agent dans un conteneur Windows pour administrer des charges conteneurisées
(shell, fichiers, processus, services, registre, administration).

## Limites

- **Pas d'écran ni d'entrées souris/clavier** : un conteneur n'a pas de session bureau
  interactive ; les commandes bureau renvoient une erreur propre.
- Le chat, l'horloge de latence et la bannière de consentement ne peuvent pas s'afficher
  (aucune session interactive) - l'agent reste stable, ces fonctions sont simplement sans effet.
- L'image de base doit correspondre à la version de Windows de l'hôte Docker.

## Construire

```powershell
# depuis windows\
dotnet publish src\RemoteAdmin.Client -c Release -r win-x64 --self-contained true -o container\publish
docker build -t argus-agent -f container\Dockerfile container
```

## Lancer

```powershell
docker run -d --name argus-agent --restart unless-stopped argus-agent `
    --server 10.0.0.5:4444 --fingerprint <empreinte-du-serveur> --psk <cle>
```

Remplacez l'adresse par celle de votre serveur Argus (`ip:port`), l'empreinte par le
certificat épinglé du serveur et la PSK si elle est activée. Sans `--fingerprint`, l'agent
accepte le certificat présenté par le premier serveur contacté (moins sûr).
