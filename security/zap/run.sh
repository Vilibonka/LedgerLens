#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."

report_root=${1:-artifacts/m9/zap}
mkdir -p "$report_root"
report_dir=$(mktemp -d "$report_root/run-XXXXXXXX")
printf 'ZAP evidence directory: %s\n' "$report_dir"
history=$(mktemp -d)
export COMPOSE_PROJECT_NAME="ledgerlens-security-$(openssl rand -hex 5)"
scanner="$COMPOSE_PROJECT_NAME-zap"
compose_started=false

cleanup() {
    docker rm -f "$scanner" >/dev/null 2>&1 || true
    rm -rf -- "$history"
    if [[ $compose_started == true ]]; then
        docker compose down --volumes --timeout 10
    fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

read -r LEDGERLENS_HTTP_PORT LEDGERLENS_DB_PORT < <(python3 - <<'PY'
import socket
with socket.socket() as http, socket.socket() as database:
    http.bind(("127.0.0.1", 0))
    database.bind(("127.0.0.1", 0))
    print(http.getsockname()[1], database.getsockname()[1])
PY
)
export LEDGERLENS_HTTP_PORT LEDGERLENS_DB_PORT
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export LEDGERLENS_MIGRATOR_PASSWORD="$(openssl rand -hex 24)"
export LEDGERLENS_RUNTIME_PASSWORD="$(openssl rand -hex 24)"
export COMPOSE_FILE=compose.yaml
export COMPOSE_DISABLE_ENV_FILE=1
docker compose config --quiet
if [[ ${LEDGERLENS_SECURITY_BUILD_OVERRIDE:-} ]]; then
    docker compose -f compose.yaml -f "$LEDGERLENS_SECURITY_BUILD_OVERRIDE" build
else
    docker compose build
fi
compose_started=true
docker compose up -d --wait --wait-timeout 90

timeout 120s python3 security/zap/capture.py "$history"
cp "$history/coverage.json" "$report_dir/coverage.json"

image=ghcr.io/zaproxy/zaproxy:2.17.1@sha256:d0fa70b1d435b883ed66ab97f8b50a5406dc75e9fbaeef80a8884293c8f9437c
tar -c -C "$history" capture.har passive.yaml |
    timeout 200s docker run --rm -i --name "$scanner" --network none --cap-drop ALL \
        --security-opt no-new-privileges --memory 1200m --cpus 2 "$image" sh -ec '
            mkdir -m 700 /tmp/ledgerlens
            tar -xf - -C /tmp/ledgerlens
            zap.sh -cmd -autorun /tmp/ledgerlens/passive.yaml >&2
            tar -c -C /tmp/ledgerlens zap-report.json imported.har
        ' > "$history/results.tar" 2> "$report_dir/engine.log"

tar -xf "$history/results.tar" -C "$history" zap-report.json imported.har
python3 security/zap/summarize.py "$history/zap-report.json" "$history/capture.har" "$history/imported.har" \
    "$report_dir/alerts.json"
