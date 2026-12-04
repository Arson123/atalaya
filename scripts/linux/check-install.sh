#!/bin/bash
# Comprueba una instalación real de Atalaya en una máquina de pruebas. Lo usa GitHub Actions; no hace falta en un equipo.
# Debe ejecutarlo un usuario normal con sudo. Desinstala Atalaya al final.
set -euo pipefail

FAILED=0
check() { if eval "$2"; then echo "OK    $1"; else echo "FALLO $1"; FAILED=1; fi; }
wait_for() { for _ in $(seq 1 60); do if eval "$1"; then return 0; fi; sleep 2; done; return 1; }

[ "$(id -u)" -ne 0 ] || { echo "Ejecútalo como usuario normal."; exit 1; }
PUBLISHED="${1:?Indica la carpeta publicada}"

check "el estado se puede leer como usuario normal" "wait_for 'atalaya --status >/tmp/estado.txt 2>&1'"
check "el estado incluye la cobertura" "grep -q 'cobertura:' /tmp/estado.txt"
cat /tmp/estado.txt

check "el socket es de atalaya y solo sirve para conectarse" "[ \"\$(stat -c '%U %a' /run/atalaya/snapshot.sock)\" = 'atalaya 666' ]"
check "el historial es solo de atalaya" "[ \"\$(sudo stat -c '%U %a' /var/lib/atalaya)\" = 'atalaya 700' ]"
check "un usuario normal no puede leer el historial" "! cat /var/lib/atalaya/history.db >/dev/null 2>&1"
check "el informe del lector solo lo lee el grupo atalaya" "[ \"\$(sudo stat -c '%U %G %a' /var/lib/atalaya-reader)\" = 'atalaya-reader atalaya 750' ]"
check "el lector dejó su informe y el de SMART" "wait_for 'sudo test -s /var/lib/atalaya-reader/reader.json && sudo test -s /var/lib/atalaya-reader/smart.json'"
check "solo root puede modificar el programa" "[ \"\$(stat -c '%U %a' /opt/atalaya/atalaya)\" = 'root 755' ]"
if [ -f /opt/atalaya/app/atalaya-app ]; then
    check "solo root puede modificar la app" "[ \"\$(stat -c '%U %a' /opt/atalaya/app/atalaya-app)\" = 'root 755' ]"
    check "la app está en el menú y se inicia con la sesión" "[ -f /usr/share/applications/atalaya.desktop ] && [ -f /etc/xdg/autostart/atalaya.desktop ]"
    check "el logo está instalado y lo usan los accesos" "[ \"\$(stat -c '%U %a' /usr/share/icons/hicolor/scalable/apps/atalaya.svg)\" = 'root 644' ] && grep -qx 'Icon=atalaya' /usr/share/applications/atalaya.desktop"
    if command -v desktop-file-validate >/dev/null; then
        check "los accesos de la app son válidos" "desktop-file-validate /usr/share/applications/atalaya.desktop /etc/xdg/autostart/atalaya.desktop"
    fi
    if command -v xvfb-run >/dev/null; then
        # Sin escritorio real: solo se comprueba que la app arranca y sigue abierta; timeout la cierra con el código 124.
        check "la app arranca y sigue abierta" "xvfb-run -a timeout 20 /opt/atalaya/app/atalaya-app >/tmp/app.txt 2>&1; [ \$? -eq 124 ]"
        tail -5 /tmp/app.txt || true
    fi
fi

MAIN="$(systemctl show -p MainPID --value atalaya.service)"
READER="$(systemctl show -p MainPID --value atalaya-reader.service)"
check "el servicio principal no tiene ningún permiso especial" "[ \"\$(ps -o user= -p $MAIN)\" = atalaya ] && grep -q '^CapEff:\s*0000000000000000$' /proc/$MAIN/status"
# CAP_DAC_READ_SEARCH (2), CAP_SYS_RAWIO (17) y CAP_SYS_ADMIN (21).
check "el lector solo tiene sus tres permisos" "[ \"\$(ps -o user= -p $READER)\" = atalaya-reader ] && grep -q '^CapEff:\s*0000000000220004$' /proc/$READER/status"
grep -E '^Cap(Eff|Bnd|Amb):' "/proc/$READER/status" || true

TODAY="$(date +%F)"
check "un usuario normal no puede registrar pruebas de memoria" "! atalaya --memory-test passed $TODAY >/dev/null 2>&1"
check "una fecha futura se rechaza" "! sudo atalaya --memory-test passed 2999-01-01 >/dev/null 2>&1"
check "se registra una prueba de memoria" "sudo atalaya --memory-test passed $TODAY"
# HU-038: sin pruebas activadas (y sin ninguna en el catálogo) se rechaza, pero queda registrado quién la pidió.
check "un usuario normal no puede pedir pruebas activas" "! atalaya --run-test smart-short </dev/null >/dev/null 2>&1"
check "una prueba activa no activada se rechaza" "! sudo atalaya --run-test smart-short </dev/null"
check "el rechazo queda registrado con la cuenta" "sudo tail -1 /var/lib/atalaya/active-tests.jsonl | grep -q '\"requestedBy\":\"$USER\".*\"outcome\":\"Rejected\"'"
check "un usuario normal no puede pedir el diagnóstico de memoria" "! atalaya --offline-diagnostic memory --case INC-1 </dev/null >/dev/null 2>&1"
check "el diagnóstico de memoria sin autorizar se rechaza y se registra" "! sudo atalaya --offline-diagnostic memory --case INC-1 </dev/null && sudo tail -1 /var/lib/atalaya/active-tests.jsonl | grep -q '\"test\":\"memory.offline\".*\"outcome\":\"Rejected\".*caso de soporte: INC-1'"
# HU-040: el diagnóstico de GPU está en el catálogo de Linux (si no, diría «la prueba no existe»).
check "el diagnóstico de GPU sin activar se rechaza y se registra" "! sudo atalaya --run-test gpu.dcgm.1 </dev/null && sudo tail -1 /var/lib/atalaya/active-tests.jsonl | grep -q '\"test\":\"gpu.dcgm.1\".*\"outcome\":\"Rejected\".*desactivadas'"
check "el temporizador de las pruebas programadas está activo" "systemctl list-timers --all --no-pager | grep -q atalaya-active-tests.timer"
check "las pruebas programadas no tienen red" "[ -n \"\$(systemctl show -p IPAddressDeny --value atalaya-active-tests.service)\" ]"
LINES="$(sudo cat /var/lib/atalaya/active-tests.jsonl | wc -l)"
check "desactivadas, las pruebas programadas no escriben nada" "sudo systemctl start atalaya-active-tests.service && [ \"\$(sudo cat /var/lib/atalaya/active-tests.jsonl | wc -l)\" -eq $LINES ]"
# Activadas, con una ventana de dos horas desde ahora: un autotest corto real en el disco de esta máquina temporal.
sudo cp /etc/atalaya/atalaya.json /tmp/atalaya.json.orig
HOUR="$(date +%H)"
sudo python3 -c "import json, sys; p = '/etc/atalaya/atalaya.json'; c = json.load(open(p)); c['activeTests'] = {'enabled': True, 'allowed': ['smart.short'], 'maintenanceWindow': {'days': ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'], 'start': '%02d:00' % int(sys.argv[1]), 'end': '%02d:00' % ((int(sys.argv[1]) + 2) % 24)}}; json.dump(c, open(p, 'w'), indent=2)" "$HOUR"
check "activadas, ejecutan el autotest corto y lo registran" "sudo timeout 900 systemctl start atalaya-active-tests.service; sudo tail -1 /var/lib/atalaya/active-tests.jsonl | grep -Eq '\"test\":\"smart.short\".*\"requestedBy\":\"programada\".*\"outcome\":\"(Passed|Failed|Error)\"'"
echo "Autotest corto en esta máquina: $(sudo tail -1 /var/lib/atalaya/active-tests.jsonl)"
check "un autotest ya hecho no se repite en la misma semana" "sudo systemctl start atalaya-active-tests.service && [ \"\$(sudo cat /var/lib/atalaya/active-tests.jsonl | wc -l)\" -eq $((LINES + 1)) ]"
sudo cp /tmp/atalaya.json.orig /etc/atalaya/atalaya.json
check "el historial sigue siendo solo de atalaya" "[ -z \"\$(sudo find /var/lib/atalaya ! -user atalaya)\" ]"

check "el servicio se reinicia tras un cierre forzado" "sudo systemctl kill -s KILL atalaya.service && sleep 15 && systemctl is-active --quiet atalaya.service && [ \"\$(systemctl show -p NRestarts --value atalaya.service)\" -ge 1 ]"
check "tras el reinicio, el estado vuelve" "wait_for 'atalaya --status >/dev/null 2>&1'"
atalaya --usage || true
systemd-analyze security atalaya.service atalaya-reader.service --no-pager | tail -3 || true

check "desinstalar conserva los datos" "sudo bash scripts/linux/uninstall.sh && sudo test -d /var/lib/atalaya && ! test -e /opt/atalaya && id atalaya >/dev/null"
check "reinstalar conserva el historial" "sudo bash scripts/linux/install.sh $PUBLISHED && wait_for 'atalaya --status >/dev/null 2>&1'"
check "borrar los datos deja el sistema limpio" "sudo bash scripts/linux/uninstall.sh --delete-data && ! sudo test -e /var/lib/atalaya && ! sudo test -e /etc/atalaya && ! id atalaya >/dev/null 2>&1 && ! id atalaya-reader >/dev/null 2>&1 && ! id atalaya-bmc >/dev/null 2>&1 && ! id atalaya-uplink >/dev/null 2>&1 && ! test -e /etc/xdg/autostart/atalaya.desktop && ! test -e /usr/share/icons/hicolor/scalable/apps/atalaya.svg"

[ "$FAILED" -eq 0 ] && echo "TODO CORRECTO" || { echo "HAY FALLOS"; exit 1; }
