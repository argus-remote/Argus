# Agent Argus dans un conteneur Windows.
#
# L'agent s'exécute en mode console : shell, fichiers, processus, services et administration
# fonctionnent. L'écran et les entrées souris/clavier ne fonctionnent PAS (pas de session
# bureau interactive dans un conteneur) - ces commandes renverront une erreur propre.
#
# 1) Publier l'agent (auto-suffisant de préférence) :
#    dotnet publish src\RemoteAdmin.Client -c Release -r win-x64 --self-contained true -o container\publish
# 2) Construire l'image (l'hôte doit être Windows en mode conteneur Windows) :
#    docker build -t argus-agent -f container\Dockerfile container
# 3) Lancer (remplacer l'adresse du serveur, l'empreinte et la PSK) :
#    docker run -d --name argus-agent --restart unless-stopped argus-agent \
#        --server 192.168.1.10:4444 --fingerprint <empreinte> --psk <clé>
#
# L'image de base doit correspondre à la version du système hôte (ex. ltsc2022).

FROM mcr.microsoft.com/windows/servercore:ltsc2022

WORKDIR C:\Argus
COPY publish\ .

# Arguments par défaut : à surcharger au lancement (docker run … --server …).
ENTRYPOINT ["RemoteAdmin.Client.exe"]
CMD ["--server", "host.docker.internal:4444"]
