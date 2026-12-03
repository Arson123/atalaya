#!/bin/bash
# Prueba de extremo a extremo de la consola central (HU-036): consola y equipo en la misma máquina temporal de
# GitHub, con Atalaya ya instalado. No hace falta en un equipo. Ejecutar como usuario normal con sudo.
set -euo pipefail

FAILED=0
check() { if eval "$2"; then echo "OK    $1"; else echo "FALLO $1"; FAILED=1; fi; }
wait_for() { for _ in $(seq 1 60); do if eval "$1"; then return 0; fi; sleep 3; done; return 1; }

[ "$(id -u)" -ne 0 ] || { echo "Ejecútalo como usuario normal."; exit 1; }
PUBLISHED="${1:?Indica la carpeta publicada de la consola}"
URL="https://127.0.0.1:8443"

check "se instala la consola" "sudo bash scripts/linux/install-console.sh $PUBLISHED"
check "sin certificado, la consola no arranca" "! systemctl is-active --quiet atalaya-console.service"
check "un usuario normal no puede crear el certificado" "! atalaya-console --create-certificate 127.0.0.1 >/dev/null 2>&1"
check "se crea el certificado" "sudo atalaya-console --create-certificate 127.0.0.1 >/tmp/huella.txt"
FINGERPRINT="$(grep -oE '([0-9A-F]{2}:){31}[0-9A-F]{2}' /tmp/huella.txt)"
check "solo root y la consola pueden leer la clave privada" "[ \"\$(sudo stat -c '%U %G %a' /etc/atalaya-console/key.pem)\" = 'root atalaya-console 640' ]"
sudo systemctl start atalaya-console.service
check "la consola escucha" "wait_for 'curl -sk -o /dev/null $URL/'"
if ! curl -sk -o /dev/null "$URL/"; then
    # Diagnóstico: por qué no responde.
    sudo systemctl status atalaya-console.service --no-pager | tail -15 || true
    sudo journalctl -u atalaya-console.service --no-pager | tail -30 || true
    sudo ss -ltnp | grep 8443 || true
    curl -skv "$URL/" 2>&1 | tail -15 || true
fi
check "Atalaya muestra la misma huella que la consola" "atalaya --show-certificate $URL | grep -q '$FINGERPRINT'"
check "la consola arranca sin consumir de más (menos de 300 MB)" "[ \"$(systemctl show -p MemoryPeak --value atalaya-console.service)\" -lt 300000000 ]"
check "la consola no tiene ningún permiso especial" "[ \"\$(ps -o user= -p \$(systemctl show -p MainPID --value atalaya-console.service))\" = atalaya-console ] && grep -q '^CapEff:\s*0000000000000000$' /proc/\$(systemctl show -p MainPID --value atalaya-console.service)/status"
check "no hay ninguna dirección para enviar órdenes" "[ \"\$(curl -sk -o /dev/null -w '%{http_code}' -X POST $URL/api/v1/command)\" = 404 ]"
check "sin token, se rechaza" "[ \"\$(curl -sk -o /dev/null -w '%{http_code}' -X POST $URL/api/v1/snapshot -d '{}')\" = 401 ]"

TOKEN="$(sudo atalaya-console --add-agent runner --lote ci | tail -1)"
check "se da de alta el equipo y se muestra su token" "[ \${#TOKEN} -eq 43 ]"
check "la consola no guarda el token" "! sudo grep -rqF \"\$TOKEN\" /var/lib/atalaya-console /etc/atalaya-console"
check "el token no se acepta como argumento" "! sudo atalaya --set-console-token \"\$TOKEN\" >/dev/null 2>&1"
check "se configura la consola en el equipo" "sudo atalaya --set-console $URL $FINGERPRINT"
check "se guarda el token cifrado" "printf '%s\n' \"\$TOKEN\" | sudo atalaya --set-console-token"
check "el servicio de envío está activo" "wait_for 'systemctl is-active --quiet atalaya-uplink.service'"
check "el servicio de envío no tiene ningún permiso especial" "grep -q '^CapEff:\s*0000000000000000$' /proc/\$(systemctl show -p MainPID --value atalaya-uplink.service)/status"
check "su red solo llega a la IP de la consola" "systemctl show atalaya-uplink.service -p IPAddressAllow | grep -q '127.0.0.1'"
check "la consola recibe el estado del equipo" "wait_for 'sudo atalaya-console --list-agents | grep runner | grep -qv \"sin datos\"'"
sudo atalaya-console --list-agents
check "el informe por modelo muestra sus discos" "sudo atalaya-console --report --by model --format csv | tee /tmp/modelo.csv | grep -q '^disk,'"
cat /tmp/modelo.csv
check "el informe por lote cuenta el equipo" "sudo atalaya-console --report --by lote --format csv | grep -q '^ci,1,0,'"
check "el token no aparece en los registros" "! sudo journalctl --no-pager -u atalaya-uplink.service -u atalaya-console.service -u atalaya.service | grep -qF \"\$TOKEN\""

check "se revoca el equipo" "sudo atalaya-console --revoke-agent runner"
check "con el token revocado, la consola lo rechaza" "wait_for 'sudo journalctl --no-pager -u atalaya-uplink.service | grep -q \"token rechazado\"'"
WRONG="$(printf '0%.0s' $(seq 1 64))"
check "con otra huella, no se envía nada" "sudo atalaya --set-console $URL $WRONG && wait_for 'sudo journalctl --no-pager -u atalaya-uplink.service | grep -q \"huella distinta\"'"
check "se deja de enviar" "sudo atalaya --forget-console && ! systemctl is-active --quiet atalaya-uplink.service"
check "se desinstala la consola sin dejar nada" "sudo bash scripts/linux/uninstall-console.sh --delete-data && ! sudo test -e /var/lib/atalaya-console && ! id atalaya-console >/dev/null 2>&1"

[ "$FAILED" -eq 0 ] && echo "TODO CORRECTO" || { echo "HAY FALLOS"; exit 1; }
