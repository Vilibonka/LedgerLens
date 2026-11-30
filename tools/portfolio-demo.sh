#!/usr/bin/env bash
set -euo pipefail
umask 077

cd "$(dirname "${BASH_SOURCE[0]}")/.."
state="$PWD/artifacts/portfolio-demo"
command=${1:-}
option=${2:-}

case "$command:$option" in
  setup:|start:|start:--build|run:|run:--inspect|stop:) ;;
  *) echo "Usage: bash tools/portfolio-demo.sh {setup|start [--build]|run [--inspect]|stop}" >&2; exit 2 ;;
esac

if [[ "$command" == setup ]]; then
  mkdir -p "$(dirname "$state")"
  if ! mkdir "$state"; then
    echo "Demo state already exists. Use start or choose a fresh checkout." >&2
    exit 1
  fi
  printf 'ledgerlens-demo-%s\n' "$(openssl rand -hex 6)" > "$state/project"
  {
    for name in POSTGRES_PASSWORD LEDGERLENS_MIGRATOR_PASSWORD LEDGERLENS_RUNTIME_PASSWORD; do
      printf '%s=%s\n' "$name" "$(openssl rand -hex 24)"
    done
    printf 'LEDGERLENS_HTTP_PORT=0\nLEDGERLENS_DB_PORT=0\n'
  } > "$state/compose.env"
fi

if [[ ! -f "$state/project" || ! -f "$state/compose.env" ]]; then
  echo "Run setup first." >&2
  exit 1
fi

unset POSTGRES_PASSWORD LEDGERLENS_MIGRATOR_PASSWORD LEDGERLENS_RUNTIME_PASSWORD LEDGERLENS_HTTP_PORT LEDGERLENS_DB_PORT
export COMPOSE_PROJECT_NAME COMPOSE_FILE="$PWD/compose.yaml" COMPOSE_ENV_FILES="$state/compose.env"
COMPOSE_PROJECT_NAME=$(cat "$state/project")
if [[ ! "$COMPOSE_PROJECT_NAME" =~ ^ledgerlens-demo-[a-f0-9]{12}$ ]]; then
  echo "Invalid disposable demo project name." >&2
  exit 1
fi

build_images() {
  if [[ -n "${LEDGERLENS_BUILD_OVERRIDE:-}" ]]; then
    docker compose -f "$COMPOSE_FILE" -f "$LEDGERLENS_BUILD_OVERRIDE" build
  else
    docker compose build
  fi
}

case "$command" in
  setup)
    npm --prefix src/web ci
    (cd src/web && npx --no-install playwright install chromium --only-shell)
    docker compose config --quiet
    build_images
    docker compose up --wait
    ;;
  start)
    if [[ "$option" == --build ]]; then build_images; fi
    docker compose up --wait
    ;;
  run)
    if [[ "$option" == --inspect && ! -t 0 ]]; then
      echo "--inspect requires an interactive terminal." >&2
      exit 2
    fi
    for suite in authentication imports reconciliation investigation advanced marketplace reporting; do
      # Keep each existing smoke journey within the local login rate limit.
      docker compose restart app
      docker compose up -d --wait
      case "$suite" in
        imports|reconciliation) python3 -B "tests/smoke/$suite.py" --browser ;;
        advanced) python3 -B tests/smoke/investigation.py --advanced ;;
        reporting) python3 -B tests/smoke/reporting.py ${option:+"$option"} ;;
        *) python3 -B "tests/smoke/$suite.py" ;;
      esac
    done
    ;;
  stop)
    docker compose down
    exit
    ;;
esac

printf 'LedgerLens: http://%s\n' "$(docker compose port app 8080)"
