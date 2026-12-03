#!/bin/bash
# Desinstala la consola central. Necesita root.
# Uso: sudo bash scripts/linux/uninstall-console.sh [--delete-data]
# Sin --delete-data conserva la configuración, el certificado, la base de datos y la cuenta.
set -euo pipefail

fail() { echo "ERROR: $*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || fail "Necesita permisos de administrador: usa sudo."
case "${1:-}" in
    "") DELETE=0 ;;
    --delete-data) DELETE=1 ;;
    *) fail "Uso: sudo bash scripts/linux/uninstall-console.sh [--delete-data]" ;;
esac

systemctl disable --now atalaya-console.service 2>/dev/null || true
rm -f /etc/systemd/system/atalaya-console.service
systemctl daemon-reload
if [ "$(readlink /usr/local/bin/atalaya-console 2>/dev/null)" = /opt/atalaya-console/atalaya-console ]; then rm -f /usr/local/bin/atalaya-console; fi
rm -rf /opt/atalaya-console

if [ "$DELETE" -eq 1 ]; then
    rm -rf /etc/atalaya-console /var/lib/atalaya-console
    id atalaya-console >/dev/null 2>&1 && userdel atalaya-console
    getent group atalaya-console >/dev/null && groupdel atalaya-console
    echo "Consola desinstalada. Se borraron la configuración, el certificado, la base de datos y la cuenta."
else
    echo "Consola desinstalada. Se conservan /etc/atalaya-console y /var/lib/atalaya-console."
fi
