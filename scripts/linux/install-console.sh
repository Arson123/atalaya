#!/bin/bash
# Instala o actualiza la consola central de Atalaya (HU-036) desde una carpeta publicada. Necesita root.
# Uso: sudo bash scripts/linux/install-console.sh <carpeta publicada de Atalaya.Console>
# Conserva la configuración, el certificado y la base de datos.
set -euo pipefail

fail() { echo "ERROR: $*" >&2; exit 1; }

SOURCE="${1:-}"
[ -n "$SOURCE" ] || fail "Indica la carpeta publicada. Uso: sudo bash scripts/linux/install-console.sh <carpeta>"
[ "$(id -u)" -eq 0 ] || fail "Necesita permisos de administrador: usa sudo."
command -v systemctl >/dev/null || fail "La consola necesita systemd."
SOURCE="$(cd "$SOURCE" && pwd)"
for file in atalaya-console atalaya-console.json atalaya-console.service; do
    [ -f "$SOURCE/$file" ] || fail "Falta $file en $SOURCE."
done
# Una carpeta que no sea normal o que pertenezca a otra cuenta podría estar preparada para engañar al instalador.
for path in /opt/atalaya-console /opt/atalaya-console.new /etc/atalaya-console /var/lib/atalaya-console /usr/local/bin/atalaya-console; do
    if [ -L "$path" ] && [ "$path" != /usr/local/bin/atalaya-console ]; then fail "$path es un enlace. Revísalo antes de continuar."; fi
done
[ ! -e /opt/atalaya-console.new ] || fail "Existe /opt/atalaya-console.new: una instalación anterior se interrumpió."

id atalaya-console >/dev/null 2>&1 || useradd --system --user-group --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin atalaya-console

cp -a "$SOURCE" /opt/atalaya-console.new
chown -R root:root /opt/atalaya-console.new
chmod -R u=rwX,go=rX /opt/atalaya-console.new
chmod 0755 /opt/atalaya-console.new/atalaya-console
systemctl stop atalaya-console.service 2>/dev/null || true
rm -rf /opt/atalaya-console.old
if [ -d /opt/atalaya-console ]; then mv /opt/atalaya-console /opt/atalaya-console.old; fi
mv /opt/atalaya-console.new /opt/atalaya-console
rm -rf /opt/atalaya-console.old

# Solo root modifica la configuración; el servicio puede leerla, y también la clave privada del certificado.
install -d -o root -g atalaya-console -m 0750 /etc/atalaya-console
if [ ! -e /etc/atalaya-console/console.json ]; then
    install -o root -g atalaya-console -m 0640 "$SOURCE/atalaya-console.json" /etc/atalaya-console/console.json
fi
install -d -o atalaya-console -g atalaya-console -m 0700 /var/lib/atalaya-console
install -o root -g root -m 0644 "$SOURCE/atalaya-console.service" /etc/systemd/system/
ln -sfn /opt/atalaya-console/atalaya-console /usr/local/bin/atalaya-console

systemctl daemon-reload
systemctl enable atalaya-console.service
# Sin certificado no se inicia.
systemctl start atalaya-console.service || true
echo "Consola instalada."
[ -e /etc/atalaya-console/key.pem ] || echo "Crea su certificado con: sudo atalaya-console --create-certificate <IP> y después: sudo systemctl start atalaya-console"
