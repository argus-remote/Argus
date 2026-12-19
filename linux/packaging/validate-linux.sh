#!/usr/bin/env bash
# Checks that a Linux host has what the Argus agent needs, feature by feature.
# Run it on the target machine before deploying: ./validate-linux.sh
set -uo pipefail

ok=0
missing=0

tool() {
  local feature="$1" command="$2" required="${3:-no}"
  printf '  %-34s ' "$feature"
  if command -v "$command" >/dev/null 2>&1; then
    echo "ok ($(command -v "$command"))"
    ok=$((ok + 1))
  else
    if [[ "$required" == "yes" ]]; then
      echo "MISSING (required)"
      missing=$((missing + 1))
    else
      echo "missing (optional)"
    fi
  fi
}

echo "== Argus Linux host check =="
echo
echo "Core"
tool "services (systemd)" systemctl yes
tool "shell" bash yes
tool "process list" ps yes
tool "/proc file system" ls yes
[[ -d /proc ]] && echo "  /proc                               ok" || { echo "  /proc                               MISSING"; missing=$((missing + 1)); }

echo
echo "Network"
tool "connections" ss
tool "ping" ping
tool "traceroute" traceroute
tool "DNS tools" getent

echo
echo "Screen and input"
tool "X11 capture (ImageMagick)" import
tool "X11 capture (ffmpeg)" ffmpeg
tool "X11 capture (scrot)" scrot
tool "Wayland capture (grim)" grim
tool "X11 input (xdotool)" xdotool
tool "Wayland input (ydotool)" ydotool
tool "Wayland typing (wtype)" wtype
if [[ -n "${DISPLAY:-}" || -n "${WAYLAND_DISPLAY:-}" ]]; then
  echo "  display                             ok (DISPLAY=${DISPLAY:-} WAYLAND_DISPLAY=${WAYLAND_DISPLAY:-})"
else
  echo "  display                             none (headless: screen/input unavailable)"
fi

echo
echo "Audio"
tool "capture (parec)" parec
tool "device list (pactl)" pactl

echo
echo "Clipboard"
tool "X11 clipboard (xclip)" xclip
tool "Wayland clipboard (wl-copy)" wl-copy

echo
echo "Administration"
tool "trash (gio)" gio
tool "scheduled tasks (crontab)" crontab
tool "journal (journalctl)" journalctl
tool "firewall (ufw)" ufw
tool "disks (lsblk)" lsblk
tool "SMART (smartctl)" smartctl
tool "PCI devices (lspci)" lspci
tool "USB devices (lsusb)" lsusb
tool "printers (lpstat)" lpstat
tool "ACL (getfacl)" getfacl
tool "locks (lsof)" lsof

echo
echo "Result: $ok tools found, $missing required missing."
echo "The agent runs without the optional tools: the matching dashboard actions show a clear error."
[[ $missing -eq 0 ]] && echo "This host is ready." || echo "Install the required tools before deploying."
