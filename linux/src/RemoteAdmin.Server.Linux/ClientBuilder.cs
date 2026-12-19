using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Builds a ready-to-deploy agent package (the Linux counterpart of the Windows
/// dashboard's "Build client…"): client.json, optional mTLS certificate, install /
/// uninstall / keepalive scripts, a systemd unit (or cron entry) and a README.
/// </summary>
internal static partial class ClientBuilder
{
    public sealed record BuildRequest(
        string? Name,
        string[]? Hosts,
        string? Psk,
        string? PinnedFingerprint,
        bool GenerateCertificate,
        string? InstallDirectory,
        string? Autostart,
        bool Keepalive,
        int ExpiresAfterDays,
        bool GuestMode,
        bool IncludeBinary,
        string? OutputName,
        string? TargetOs = null,
        int ReconnectDelayMs = 5000,
        string? Mutex = null,
        string? Proxy = null,
        string? InstallName = null,
        string? StartupName = null,
        bool Hidden = false,
        bool LogToFile = true);

    public sealed record BuildResult(byte[] Zip, string FileName, string Summary);

    public static BuildResult Build(
        BuildRequest request,
        ServerConfig config,
        X509Certificate2 serverCertificate,
        X509Certificate2? authority,
        string? agentBinaryPath,
        string? windowsAgentBinaryPath = null)
    {
        var (certificatePfx, certificateFingerprint) = BuildCertificate(request, config, authority);
        if (string.Equals(request.TargetOs, "windows", StringComparison.OrdinalIgnoreCase))
        {
            return BuildWindows(request, config, serverCertificate, certificatePfx, certificateFingerprint, windowsAgentBinaryPath);
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? Environment.MachineName : request.Name.Trim();
        var hosts = (request.Hosts ?? Array.Empty<string>())
            .Select(host => host.Trim())
            .Where(host => host.Length > 0)
            .ToArray();
        if (hosts.Length == 0)
        {
            hosts = new[] { $"changeme.example.net:{config.Port}" };
        }

        var fingerprint = string.IsNullOrWhiteSpace(request.PinnedFingerprint)
            ? Certificates.Fingerprint(serverCertificate)
            : request.PinnedFingerprint.Trim();
        var installDirectory = string.IsNullOrWhiteSpace(request.InstallDirectory)
            ? "/opt/argus/agent"
            : request.InstallDirectory.Trim();
        var autostart = (request.Autostart ?? "systemd").ToLowerInvariant();
        var summary = new List<string>();

        if (certificateFingerprint is not null)
        {
            summary.Add("mTLS certificate (fingerprint allowed on this server)");
        }

        var clientJson = JsonSerializer.Serialize(new
        {
            hosts,
            reconnectDelayMs = Math.Clamp(request.ReconnectDelayMs <= 0 ? 5000 : request.ReconnectDelayMs, 500, 600_000),
            name,
            psk = request.Psk ?? config.Psk ?? "",
            pinnedFingerprint = fingerprint,
            mutex = string.IsNullOrWhiteSpace(request.Mutex) ? null : request.Mutex.Trim(),
            proxy = string.IsNullOrWhiteSpace(request.Proxy) ? null : request.Proxy.Trim(),
            guestMode = request.GuestMode,
            expiresAfterDays = Math.Max(0, request.ExpiresAfterDays),
            logToFile = request.LogToFile
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

        var includeBinary = request.IncludeBinary && agentBinaryPath is not null && File.Exists(agentBinaryPath);
        var binaryName = string.IsNullOrWhiteSpace(request.InstallName)
            ? (includeBinary ? Path.GetFileName(agentBinaryPath!) : "argus-agent")
            : request.InstallName.Trim();
        var installScript = InstallScript(name, installDirectory, autostart, request.Keepalive, binaryName);
        var uninstallScript = UninstallScript(installDirectory, autostart, binaryName);
        var keepaliveScript = KeepAliveScript(installDirectory, binaryName);
        var serviceUnit = ServiceUnit(installDirectory, binaryName);
        var readme = Readme(name, hosts, installDirectory, autostart, certificateFingerprint is not null, request.GuestMode);

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            AddText(zip, "client.json", clientJson);
            AddText(zip, "install-agent.sh", installScript, executable: true);
            AddText(zip, "uninstall-agent.sh", uninstallScript, executable: true);
            if (request.Keepalive)
            {
                AddText(zip, "keepalive.sh", keepaliveScript, executable: true);
            }

            if (autostart == "systemd")
            {
                AddText(zip, "argus-agent.service", serviceUnit);
            }

            AddText(zip, "LISEZMOI.txt", readme);
            if (certificatePfx is not null)
            {
                AddBinary(zip, "client.pfx", certificatePfx);
            }

            if (includeBinary)
            {
                AddBinary(zip, binaryName, File.ReadAllBytes(agentBinaryPath!));
                summary.Add("agent binary " + binaryName);
            }
        }

        summary.Insert(0, $"agent \"{name}\" → {string.Join(", ", hosts)}");
        summary.Add(autostart == "none" ? "no autostart" : autostart + " autostart");
        if (request.Keepalive)
        {
            summary.Add("keepalive");
        }

        var fileName = SanitizeFileName(string.IsNullOrWhiteSpace(request.OutputName) ? $"Argus.Agent-{name}" : request.OutputName!) + ".zip";
        return new BuildResult(buffer.ToArray(), fileName, string.Join("\n", summary));
    }

    private static string SanitizeFileName(string name) =>
        string.Join("_", name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();

    /// <summary>Optional mTLS identity: signed by the internal CA when it exists, self-signed otherwise.</summary>
    private static (byte[]? Pfx, string? Fingerprint) BuildCertificate(
        BuildRequest request,
        ServerConfig config,
        X509Certificate2? authority)
    {
        if (!request.GenerateCertificate)
        {
            return (null, null);
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? Environment.MachineName : request.Name.Trim();
        using var clientCertificate = authority is not null
            ? Certificates.CreateClientCertificateSignedBy(authority, $"CN=Argus {name}")
            : Certificates.CreateClientCertificate($"CN=Argus {name}");
        var fingerprint = Certificates.Fingerprint(clientCertificate);
        if (!config.AllowedClientFingerprints.Contains(fingerprint, StringComparer.OrdinalIgnoreCase))
        {
            config.AllowedClientFingerprints.Add(fingerprint);
            config.Save();
        }

        return (clientCertificate.Export(X509ContentType.Pfx), fingerprint);
    }

    private static void AddText(ZipArchive zip, string path, string content, bool executable = false)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        if (executable)
        {
            // 0755 stored in the external attributes (unzip keeps the mode on Unix).
            entry.ExternalAttributes = Convert.ToInt32("100755", 8) << 16;
        }

        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content.Replace("\r\n", "\n"));
    }

    private static void AddBinary(ZipArchive zip, string path, byte[] content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static string ServiceUnit(string installDirectory, string binaryName) => $"""
[Unit]
Description=Argus agent (remote administration)
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
WorkingDirectory={installDirectory}
ExecStart={installDirectory}/{binaryName}
Restart=always
RestartSec=10

[Install]
WantedBy=multi-user.target
""";

    private static string InstallScript(string name, string installDirectory, string autostart, bool keepalive, string binaryName) => $"""
#!/usr/bin/env bash
# Argus agent installer - {name}
set -euo pipefail
HERE="$(cd "$(dirname "$BASH_SOURCE")" && pwd)"
INSTALL_DIR="{installDirectory}"

echo "== Installing Argus agent to $INSTALL_DIR =="
mkdir -p "$INSTALL_DIR"
cp -f "$HERE"/* "$INSTALL_DIR"/ 2>/dev/null || true
rm -f "$INSTALL_DIR/install-agent.sh" "$INSTALL_DIR/uninstall-agent.sh"
chmod 600 "$INSTALL_DIR/client.json"
if [[ -f "$INSTALL_DIR/client.pfx" ]]; then chmod 600 "$INSTALL_DIR/client.pfx"; fi
BINARY="$INSTALL_DIR/{binaryName}"
if [[ -f "$BINARY" ]]; then chmod 755 "$BINARY"; fi

{(autostart == "systemd" ? """
if [[ $EUID -eq 0 ]]; then
  install -m 644 "$HERE/argus-agent.service" /etc/systemd/system/argus-agent.service
  systemctl daemon-reload
  systemctl enable --now argus-agent.service
  echo "Installed as a system service (systemctl status argus-agent)."
else
  mkdir -p ~/.config/systemd/user
  sed "s|WantedBy=multi-user.target|WantedBy=default.target|" "$HERE/argus-agent.service" > ~/.config/systemd/user/argus-agent.service
  systemctl --user daemon-reload
  systemctl --user enable --now argus-agent.service
  echo "Installed as a user service (systemctl --user status argus-agent)."
  echo "Run 'loginctl enable-linger $USER' to keep it running without login."
fi
""" : autostart == "cron" ? """
if [[ -n "$BINARY" ]]; then
  LINE="@reboot $BINARY >/dev/null 2>&1 # argus-agent"
  ( crontab -l 2>/dev/null | grep -v '# argus-agent' ; echo "$LINE" ) | crontab -
  echo "Autostart added to cron (@reboot)."
fi
""" : "" )}
{(keepalive ? """
# Keepalive: restart the agent if it stops (systemd already does this).
if [[ "{autostart}" != "systemd" && -n "$BINARY" ]]; then
  nohup bash "$INSTALL_DIR/keepalive.sh" >/dev/null 2>&1 &
  echo "Keepalive started."
fi
""" : "")}
{(autostart == "none" ? """
if [[ -n "$BINARY" ]]; then
  nohup "$BINARY" >/dev/null 2>&1 &
  echo "Agent started in the background."
fi
""" : "")}
echo "Done. Logs: $INSTALL_DIR/agent.log"
""";

    private static string UninstallScript(string installDirectory, string autostart, string binaryName) => $"""
#!/usr/bin/env bash
# Removes the Argus agent.
set -euo pipefail
INSTALL_DIR="{installDirectory}"

systemctl disable --now argus-agent.service 2>/dev/null || true
systemctl --user disable --now argus-agent.service 2>/dev/null || true
rm -f /etc/systemd/system/argus-agent.service ~/.config/systemd/user/argus-agent.service
systemctl daemon-reload 2>/dev/null || true
crontab -l 2>/dev/null | grep -v '# argus-agent' | crontab - 2>/dev/null || true
pkill -f "$INSTALL_DIR/{binaryName}" 2>/dev/null || true
rm -rf "$INSTALL_DIR"
echo "Argus agent removed."
""";

    private static string KeepAliveScript(string installDirectory, string binaryName) => $"""
#!/usr/bin/env bash
# Restarts the Argus agent if it stops (checks every minute).
INSTALL_DIR="{installDirectory}"
BINARY="$INSTALL_DIR/{binaryName}"
while true; do
  if [[ -f "$BINARY" ]] && ! pgrep -f "$BINARY" >/dev/null 2>&1; then
    nohup "$BINARY" >> "$INSTALL_DIR/agent.log" 2>&1 &
  fi
  sleep 60
done
""";

    private static string Readme(string name, string[] hosts, string installDirectory, string autostart, bool hasCertificate, bool guestMode) => $"""
ARGUS AGENT - {name}
====================

Contenu du paquet
-----------------
  client.json          configuration (serveurs, PSK, empreinte épinglée)
  install-agent.sh     installation + démarrage automatique
  uninstall-agent.sh   suppression complète
{(autostart == "systemd" ? "  argus-agent.service  unité systemd (système ou utilisateur)\n" : "")}{(hasCertificate ? "  client.pfx           identité mTLS de ce déploiement\n" : "")}  LISEZMOI.txt         ce fichier

Installation
------------
  1. Copiez ce dossier sur la machine cible.
  2. chmod +x install-agent.sh && ./install-agent.sh
     (en root : service système ; sinon : service utilisateur)

Serveurs configurés : {string.Join(", ", hosts)}
Dossier d'installation : {installDirectory}
{(guestMode ? "Mode invité : seules les commandes de lecture sont acceptées.\n" : "")}
Sécurité
--------
- Ne réutilisez pas ce paquet ailleurs : {(hasCertificate ? "client.pfx identifie ce déploiement" : "chaque déploiement doit avoir sa configuration")}.
- Le serveur est épinglé par empreinte : si son certificat change, l'agent s'arrête.
- client.json contient la PSK : gardez-le en 600.

Administration
--------------
Ouvrez le dashboard web du serveur, la machine apparaîtra dans la liste.
""";
}
