# Argus server (Linux / web edition) - headless dashboard + agent listener.
# Build from the linux/ folder:
#   docker build -f packaging/docker/Dockerfile -t argus-server .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Restore first, from the project files only, so layers cache well.
COPY src/RemoteAdmin.Shared/RemoteAdmin.Shared.csproj src/RemoteAdmin.Shared/
COPY src/RemoteAdmin.Server.Linux/RemoteAdmin.Server.Linux.csproj src/RemoteAdmin.Server.Linux/
RUN dotnet restore src/RemoteAdmin.Server.Linux/RemoteAdmin.Server.Linux.csproj

COPY src/ src/
RUN dotnet publish src/RemoteAdmin.Server.Linux -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out ./

# server.json, certificates and audit live in /data (mounted volume).
ENV ARGUS_CONFIG_DIR=/data
VOLUME ["/data"]

# 4444: agents (TLS/mTLS/PSK) and HTTPS dashboard, 8080: web dashboard.
EXPOSE 4444 8080

ENTRYPOINT ["dotnet", "argus-server.dll"]
