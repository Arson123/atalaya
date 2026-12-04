#!/bin/bash
# Desinstala Atalaya para Linux. Necesita root.
# Uso: sudo bash scripts/linux/uninstall.sh [--delete-data]
# Sin --delete-data conserva la configuración, el historial y las cuentas, para poder reinstalar sin perder datos.
set -euo pipefail

fail() { echo "ERROR: $*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "Necesita permisos de administrador: usa sudo."
case "${1:-}" in
    "") DELETE=0 ;;
    --delete-data) DELETE=1 ;;
    *) fail "Uso: sudo bash scripts/linux/uninstall.sh [--delete-data]" ;;
esac

systemctl disable --now atalaya.service atalaya-reader.service atalaya-bmc.service atalaya-uplink.service atalaya-active-tests.timer 2>/dev/null || true
# Si hay un autotest en marcha, al detenerse lo cancela también en el disco.
systemctl stop atalaya-active-tests.service 2>/dev/null || true
rm -f /etc/systemd/system/atalaya.service /etc/systemd/system/atalaya-reader.service /etc/systemd/system/atalaya-bmc.service     /etc/systemd/system/atalaya-uplink.service /etc/systemd/system/atalaya-active-tests.service /etc/systemd/system/atalaya-active-tests.timer
rm -rf /etc/systemd/system/atalaya-bmc.service.d /etc/systemd/system/atalaya-uplink.service.d
systemctl daemon-reload
if [ "$(readlink /usr/local/bin/atalaya 2>/dev/null)" = /opt/atalaya/atalaya ]; then rm -f /usr/local/bin/atalaya; fi
rm -f /usr/share/applications/atalaya.desktop /etc/xdg/autostart/atalaya.desktop /usr/share/icons/hicolor/scalable/apps/atalaya.svg
rm -rf /opt/atalaya

if [ "$DELETE" -eq 1 ]; then
    rm -rf /etc/atalaya /var/lib/atalaya /var/lib/atalaya-reader /var/lib/atalaya-bmc
    id atalaya-bmc >/dev/null 2>&1 && userdel atalaya-bmc
    id atalaya-uplink >/dev/null 2>&1 && userdel atalaya-uplink
    getent group atalaya-uplink >/dev/null && groupdel atalaya-uplink
    id atalaya-reader >/dev/null 2>&1 && userdel atalaya-reader
    id atalaya >/dev/null 2>&1 && userdel atalaya
    getent group atalaya >/dev/null && groupdel atalaya
    echo "Atalaya desinstalado. Se borraron la configuración, el historial y las cuentas."
else
    echo "Atalaya desinstalado. Se conservan /etc/atalaya (con las credenciales cifradas del BMC y de la consola), /var/lib/atalaya y /var/lib/atalaya-reader."
fi
