#!/bin/bash
# Instala o actualiza Atalaya para Linux desde una carpeta publicada. Necesita root.
# Uso: sudo bash scripts/linux/install.sh <carpeta publicada>
# Si la carpeta incluye la app en app/, también la instala con su acceso en el menú y el inicio con la sesión.
# Conserva la configuración y el historial. No instala smartmontools ni rasdaemon.
set -euo pipefail

fail() { echo "ERROR: $*" >&2; exit 1; }

SOURCE="${1:-}"
[ -n "$SOURCE" ] || fail "Indica la carpeta publicada. Uso: sudo bash scripts/linux/install.sh <carpeta>"
[ "$(id -u)" -eq 0 ] || fail "Necesita permisos de administrador: usa sudo."
command -v systemctl >/dev/null || fail "Atalaya necesita systemd."
SOURCE="$(cd "$SOURCE" && pwd)"
for file in atalaya atalaya.linux.json atalaya.service atalaya-reader.service atalaya-bmc.service atalaya-uplink.service atalaya-active-tests.service atalaya-active-tests.timer; do
    [ -f "$SOURCE/$file" ] || fail "Falta $file en $SOURCE."
done

# Una carpeta que no sea normal o que pertenezca a otra cuenta podría estar preparada para engañar al instalador.
for path in /opt/atalaya /opt/atalaya.new /etc/atalaya /etc/atalaya/credentials /var/lib/atalaya /var/lib/atalaya-reader /var/lib/atalaya-bmc /usr/local/bin/atalaya; do
    if [ -L "$path" ] && [ "$path" != /usr/local/bin/atalaya ]; then fail "$path es un enlace. Revísalo antes de continuar."; fi
done
for path in /opt/atalaya /etc/atalaya; do
    if [ -e "$path" ] && { [ ! -d "$path" ] || [ "$(stat -c %u "$path")" != 0 ]; }; then
        fail "$path no es una carpeta de root. Revísala antes de continuar."
    fi
done
[ ! -e /opt/atalaya.new ] || fail "Existe /opt/atalaya.new: una instalación anterior se interrumpió. Revísala antes de borrarla."

# Cuentas del sistema, sin carpeta personal ni inicio de sesión.
getent group atalaya >/dev/null || groupadd --system atalaya
id atalaya >/dev/null 2>&1 || useradd --system --gid atalaya --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin atalaya
id atalaya-reader >/dev/null 2>&1 || useradd --system --gid atalaya --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin atalaya-reader
id atalaya-bmc >/dev/null 2>&1 || useradd --system --gid atalaya --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin atalaya-bmc
# El servicio de envío a la consola no pertenece al grupo atalaya: solo lee el canal local, como la app.
id atalaya-uplink >/dev/null 2>&1 || useradd --system --user-group --no-create-home --home-dir /nonexistent --shell /usr/sbin/nologin atalaya-uplink

# El programa se prepara aparte y se cambia de una vez. Solo root puede modificarlo.
cp -a "$SOURCE" /opt/atalaya.new
chown -R root:root /opt/atalaya.new
chmod -R u=rwX,go=rX /opt/atalaya.new
chmod 0755 /opt/atalaya.new/atalaya
if [ -f /opt/atalaya.new/app/atalaya-app ]; then chmod 0755 /opt/atalaya.new/app/atalaya-app; fi
systemctl stop atalaya.service atalaya-reader.service atalaya-bmc.service atalaya-uplink.service atalaya-active-tests.timer atalaya-active-tests.service 2>/dev/null || true
rm -rf /opt/atalaya.old
if [ -d /opt/atalaya ]; then mv /opt/atalaya /opt/atalaya.old; fi
mv /opt/atalaya.new /opt/atalaya
rm -rf /opt/atalaya.old

install -d -o root -g root -m 0755 /etc/atalaya
if [ ! -e /etc/atalaya/atalaya.json ]; then
    install -o root -g root -m 0644 "$SOURCE/atalaya.linux.json" /etc/atalaya/atalaya.json
fi
# Solo root puede leer la credencial cifrada del BMC.
install -d -o root -g root -m 0700 /etc/atalaya/credentials
install -o root -g root -m 0644 "$SOURCE/atalaya.service" "$SOURCE/atalaya-reader.service" "$SOURCE/atalaya-bmc.service" "$SOURCE/atalaya-uplink.service" "$SOURCE/atalaya-active-tests.service" "$SOURCE/atalaya-active-tests.timer" /etc/systemd/system/
ln -sfn /opt/atalaya/atalaya /usr/local/bin/atalaya
if [ -f /opt/atalaya/app/atalaya-app ]; then
    install -o root -g root -m 0644 "$SOURCE/atalaya.desktop" /usr/share/applications/atalaya.desktop
    install -o root -g root -m 0644 "$SOURCE/atalaya-autostart.desktop" /etc/xdg/autostart/atalaya.desktop
    install -D -o root -g root -m 0644 "$SOURCE/atalaya.svg" /usr/share/icons/hicolor/scalable/apps/atalaya.svg
    echo "App instalada: ábrela desde el menú de aplicaciones. Se iniciará en la bandeja con cada sesión."
fi

systemctl daemon-reload
systemctl enable --now atalaya-reader.service atalaya.service
# Sin BMC configurado y sin credencial no se inicia.
systemctl enable atalaya-bmc.service atalaya-uplink.service
systemctl start atalaya-bmc.service atalaya-uplink.service || true
# Cada hora comprueba si toca un autotest SMART. Sin activeTests.enabled no hace nada.
systemctl enable --now atalaya-active-tests.timer
echo "Atalaya instalado. Comprueba el estado con: atalaya --status"
command -v smartctl >/dev/null || echo "Aviso: falta smartmontools; los discos saldrán en Unknown."
systemctl is-active --quiet rasdaemon.service || echo "Aviso: rasdaemon no está activo; los errores Machine Check saldrán en Unknown."
