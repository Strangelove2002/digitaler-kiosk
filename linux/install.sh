#!/usr/bin/env bash
# Installiert oder aktualisiert den Digitalen Kiosk unter Debian/Ubuntu (z. B. Proxmox-LXC).
# Aufruf als root im entpackten Ordner:
#   bash install.sh                         # Installation / Update
#   bash install.sh /root/kiosk-daten.tar.gz  # zusätzlich Daten vom Windows-PC übernehmen
set -euo pipefail

APP_DIR=/opt/kiosk
DATA_DIR=/var/lib/kiosk
SRC="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
IMPORT="${1:-}"

[ "$(id -u)" -eq 0 ] || { echo "Bitte als root ausführen."; exit 1; }
[ -f "$SRC/Kiosk.Host" ] || { echo "Kiosk.Host nicht gefunden – im entpackten Ordner ausführen."; exit 1; }
[ "$SRC" != "$APP_DIR" ] || { echo "Bitte nicht aus $APP_DIR heraus ausführen, sondern aus dem entpackten Ordner."; exit 1; }
if [ -n "$IMPORT" ] && [ ! -f "$IMPORT" ]; then echo "Datei $IMPORT nicht gefunden."; exit 1; fi

echo "==> Pakete installieren (ICU für Datums-/Zahlenformate)"
apt-get update -qq
ICU_PKG="$(apt-cache search --names-only '^libicu[0-9]+$' | awk '{print $1}' | sort -V | tail -n1)"
apt-get install -y -qq ca-certificates curl "${ICU_PKG}"

echo "==> Benutzer und Ordner"
id kiosk >/dev/null 2>&1 || useradd --system --home-dir "$DATA_DIR" --shell /usr/sbin/nologin kiosk
mkdir -p "$APP_DIR" "$DATA_DIR"
systemctl stop kiosk 2>/dev/null || true

echo "==> Programm nach $APP_DIR kopieren"
find "$APP_DIR" -mindepth 1 -delete
cp -a "$SRC"/. "$APP_DIR"/
rm -f "$APP_DIR/install.sh" "$APP_DIR/kiosk.service"
chmod +x "$APP_DIR/Kiosk.Host"
chown -R root:root "$APP_DIR"

if [ -n "$IMPORT" ]; then
  echo "==> Daten übernehmen aus $IMPORT"
  if [ -f "$DATA_DIR/kiosk.db" ]; then
    BK="$DATA_DIR/vor-import-$(date +%Y%m%d-%H%M%S)"
    mkdir -p "$BK"
    find "$DATA_DIR" -maxdepth 1 -mindepth 1 ! -name 'vor-import-*' -exec mv {} "$BK"/ \;
    echo "    Bisherige Daten gesichert nach $BK"
  fi
  tar -xzf "$IMPORT" -C "$DATA_DIR"
  rm -f "$DATA_DIR/settings.json"   # Windows-Einstellungen nicht übernehmen
fi

# Standard: nur lokal erreichbar (Zugriff von außen über Cloudflare Tunnel im selben Container)
if [ ! -f "$DATA_DIR/settings.json" ]; then
  printf '{\n  "Port": 5080,\n  "LanAccess": false\n}\n' > "$DATA_DIR/settings.json"
fi
chown -R kiosk:kiosk "$DATA_DIR"
chmod 750 "$DATA_DIR"

echo "==> Dienst einrichten und starten"
install -m 644 "$SRC/kiosk.service" /etc/systemd/system/kiosk.service
systemctl daemon-reload
systemctl enable --now kiosk
sleep 4
systemctl --no-pager --lines=0 status kiosk || true
echo
echo "Letzte Meldungen (beim ersten Start steht hier das Admin-Passwort):"
journalctl -u kiosk -n 25 --no-pager
echo
if curl -fs -o /dev/null http://localhost:5080/; then
  echo "OK: Der Kiosk antwortet unter http://localhost:5080"
else
  echo "Achtung: Der Kiosk antwortet (noch) nicht. Prüfen mit:  journalctl -u kiosk -e"
fi
