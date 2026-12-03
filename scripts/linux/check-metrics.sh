#!/bin/bash
# Comprueba el archivo de métricas y las reglas con las herramientas oficiales de Prometheus. Lo usa GitHub Actions,
# en una máquina temporal con Atalaya instalado; no hace falta en un equipo. Ejecutar como usuario normal con sudo.
set -euo pipefail

FAILED=0
check() { if eval "$2"; then echo "OK    $1"; else echo "FALLO $1"; FAILED=1; fi; }
wait_for() { for _ in $(seq 1 60); do if eval "$1"; then return 0; fi; sleep 3; done; return 1; }

[ "$(id -u)" -ne 0 ] || { echo "Ejecútalo como usuario normal."; exit 1; }
# Imágenes oficiales fijadas por su huella.
PROMETHEUS="prom/prometheus:v3.13.6-distroless@sha256:87693aa00ec4c4460b9ee0d24ae687a456c6c05a3969a6ef094e5252789fd1e7"
ALERTMANAGER="prom/alertmanager:v0.35.1@sha256:4e3d029e69c7f61dd53a2b31a3dc427a2b81736cffca185c0854075e07969e36"
RULES="$(cd "$(dirname "$0")/../../deploy/prometheus" && pwd)"
promtool() { docker run --rm -i -v "$RULES:/p:ro" --entrypoint /bin/promtool "$PROMETHEUS" "$@"; }
amtool() { docker run --rm -v "$RULES:/p:ro" --entrypoint /bin/amtool "$ALERTMANAGER" "$@"; }

check "sin activarlo, Atalaya no escribe métricas" "! test -e /run/atalaya/atalaya.prom"
sudo python3 -c 'import json; p="/etc/atalaya/atalaya.json"; c=json.load(open(p)); c["exportMetrics"]=True; json.dump(c, open(p, "w"), indent=2)'
sudo systemctl restart atalaya.service
check "al activarlo, escribe el archivo de métricas" "wait_for 'test -s /run/atalaya/atalaya.prom'"
check "cualquier usuario puede leerlo, pero no modificarlo" "[ \"\$(stat -c '%U %a' /run/atalaya/atalaya.prom)\" = 'atalaya 644' ]"
head -20 /run/atalaya/atalaya.prom
check "Prometheus acepta el archivo" "promtool check metrics < /run/atalaya/atalaya.prom"
check "las reglas son válidas" "promtool check rules /p/atalaya-rules.yml"
check "las reglas avisan según la gravedad" "promtool test rules /p/atalaya-rules.test.yml"
check "la configuración de Alertmanager es válida" "amtool check-config /p/alertmanager-example.yml"
check "Critical va a guardia" "amtool config routes test --config.file=/p/alertmanager-example.yml --verify.receivers=guardia severity=critical"
check "Warning y Unknown van a soporte" "amtool config routes test --config.file=/p/alertmanager-example.yml --verify.receivers=soporte severity=warning"

[ "$FAILED" -eq 0 ] && echo "TODO CORRECTO" || { echo "HAY FALLOS"; exit 1; }
