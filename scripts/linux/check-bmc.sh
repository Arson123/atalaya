#!/bin/bash
# Prueba de extremo a extremo del servicio del BMC con el simulador oficial de DMTF. Lo usa GitHub Actions, en una
# máquina temporal con Atalaya ya instalado; no hace falta en un equipo. Ejecutar como usuario normal con sudo.
set -euo pipefail

FAILED=0
check() { if eval "$2"; then echo "OK    $1"; else echo "FALLO $1"; FAILED=1; fi; }
wait_for() { for _ in $(seq 1 60); do if eval "$1"; then return 0; fi; sleep 3; done; return 1; }

[ "$(id -u)" -ne 0 ] || { echo "Ejecútalo como usuario normal."; exit 1; }
PASSWORD="S3cr3t-Atalaya-BMC"
URL="https://127.0.0.1:8443"
# Simulador de DMTF 1.3.0, fijado por su huella. Solo escucha en esta máquina temporal y no comprueba contraseñas.
IMAGE="dmtf/redfish-mockup-server@sha256:4e33a3a6912e15bcc9ea9cd12151e24242f1ea7c52d2d374cd034de8265b2095"

CERTS="$(mktemp -d)"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj "/CN=bmc-prueba" -addext "subjectAltName=IP:127.0.0.1" \
    -keyout "$CERTS/bmc.key" -out "$CERTS/bmc.crt" 2>/dev/null
chmod 0644 "$CERTS/bmc.key"
docker run -d --name bmc-prueba -p 127.0.0.1:8443:8443 -v "$CERTS:/certs:ro" "$IMAGE" \
    -p 8443 -s --cert /certs/bmc.crt --key /certs/bmc.key >/dev/null
FINGERPRINT="$(openssl x509 -in "$CERTS/bmc.crt" -outform DER | sha256sum | cut -d' ' -f1 | tr a-f A-F | sed 's/../&:/g; s/:$//')"
wait_for "curl -sk $URL/redfish/v1 >/dev/null"

check "la huella que muestra Atalaya es la del certificado" "atalaya --show-bmc-certificate $URL | grep -q '$FINGERPRINT'"
check "un usuario normal no puede guardar la credencial" "! printf 'admin\n$PASSWORD\n' | atalaya --set-bmc-credential >/dev/null 2>&1"
check "la credencial no se acepta como argumento" "! sudo atalaya --set-bmc-credential '$PASSWORD' >/dev/null 2>&1"
check "se guarda la credencial cifrada" "printf 'admin\n$PASSWORD\n' | sudo atalaya --set-bmc-credential"
check "solo root puede leer la credencial cifrada" "[ \"\$(sudo stat -c '%U %a' /etc/atalaya/credentials/bmc.cred)\" = 'root 600' ] && [ \"\$(sudo stat -c '%U %a' /etc/atalaya/credentials)\" = 'root 700' ]"
check "el archivo cifrado no contiene la contraseña" "! sudo grep -q '$PASSWORD' /etc/atalaya/credentials/bmc.cred"
check "se configura el BMC" "sudo atalaya --set-bmc $URL $FINGERPRINT"
check "el servicio del BMC está activo" "wait_for 'systemctl is-active --quiet atalaya-bmc.service'"
check "su red solo llega a la IP del BMC" "systemctl show atalaya-bmc.service -p IPAddressAllow | grep -q '127.0.0.1' && systemctl show atalaya-bmc.service -p IPAddressDeny | grep -Eq '0.0.0.0/0|any'"
check "el servicio del BMC no tiene ningún permiso especial" "grep -q '^CapEff:\s*0000000000000000$' /proc/\$(systemctl show -p MainPID --value atalaya-bmc.service)/status"
check "un usuario normal no puede leer la credencial descifrada" "! cat /run/credentials/atalaya-bmc.service/bmc >/dev/null 2>&1"
check "el estado muestra la alimentación y los datos del BMC" "wait_for 'atalaya --status >/tmp/bmc-estado.txt 2>&1 && grep -q \"^\[power\]\" /tmp/bmc-estado.txt && ! grep -q \"bmc.read\" /tmp/bmc-estado.txt'"
cat /tmp/bmc-estado.txt
check "la contraseña no aparece en el estado, el informe ni los registros" "! grep -q '$PASSWORD' /tmp/bmc-estado.txt && ! sudo grep -rq '$PASSWORD' /var/lib/atalaya-bmc /var/lib/atalaya/logs && ! sudo journalctl --no-pager -u atalaya-bmc.service -u atalaya.service | grep -q '$PASSWORD'"

WRONG="$(printf '0%.0s' $(seq 1 64))"
check "con otra huella, no se conecta y lo indica" "sudo atalaya --set-bmc $URL $WRONG && wait_for 'atalaya --status 2>&1 | grep -q \"huella distinta\"'"
check "se deja de leer el BMC" "sudo atalaya --forget-bmc && sudo atalaya --forget-bmc-credential && ! systemctl is-active --quiet atalaya-bmc.service"

docker rm -f bmc-prueba >/dev/null
rm -rf "$CERTS"
[ "$FAILED" -eq 0 ] && echo "TODO CORRECTO" || { echo "HAY FALLOS"; exit 1; }
