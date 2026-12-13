#!/usr/bin/env bash
set -euo pipefail
if [[ -n ${MINIBUS_VERIFICATION_REPORT:-} && $MINIBUS_VERIFICATION_REPORT != /* ]]; then
    export MINIBUS_VERIFICATION_REPORT="$PWD/$MINIBUS_VERIFICATION_REPORT"
fi
cd "$(dirname "${BASH_SOURCE[0]}")/.."

case "$*" in
    ""|--solution|--preflight|--isolated|"--isolated --solution"|"--solution --isolated") ;;
    *) echo "Usage: $0 [--solution] [--isolated] | --preflight" >&2; exit 2 ;;
esac

if [[ -n ${MINIBUS_VERIFICATION_REPORT:-} ]] && command -v python3 >/dev/null; then
    trap 'python3 eng/verification_report.py "$@" || true' EXIT
fi

export MINIBUS_CONTAINER_RUNTIME="${MINIBUS_CONTAINER_RUNTIME:-podman}"
case "$MINIBUS_CONTAINER_RUNTIME" in
    podman|docker) ;;
    *) echo "MINIBUS_CONTAINER_RUNTIME must be podman or docker." >&2; exit 1 ;;
esac

if [[ ${1:-} == --preflight ]]; then
    command -v python3 >/dev/null || { echo "Install Python 3.8+ to run preflight." >&2; exit 1; }
    exec python3 eng/run-integration.py --preflight
fi

for tool in "$MINIBUS_CONTAINER_RUNTIME" python3 dotnet; do
    command -v "$tool" >/dev/null || { echo "Missing required command: $tool" >&2; exit 1; }
done

if [[ "$MINIBUS_CONTAINER_RUNTIME" == docker ]]; then
    docker info >/dev/null
    docker compose version
else
    if [[ $(uname -s) == Darwin ]]; then
        socket=$(podman machine inspect --format '{{.ConnectionInfo.PodmanSocket.Path}}')
        export DOCKER_HOST="unix://$socket"
        export TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE=/var/run/docker.sock
        export TESTCONTAINERS_RYUK_DISABLED=true
    else
        export DOCKER_HOST="${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/podman/podman.sock}"
    fi

    if ! podman --url "$DOCKER_HOST" info >/dev/null 2>&1; then
        echo "Podman API unavailable. Start the Podman machine or socket and retry." >&2
        exit 1
    fi
fi

# Always target disposable local services, even in a shell configured for external tests.
unset MINIBUS_SERVICEBUS_EMULATOR_CONNECTION_STRING MINIBUS_SQLSERVER_TEST_CONNECTION_STRING
unset MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING
export MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=false MINIBUS_BILLING_SQL_PORT=14333
unset MINIBUS_ISOLATED_NAME MINIBUS_ISOLATED_SQL
unset MINIBUS_PORT_5672 MINIBUS_PORT_5300 MINIBUS_PORT_10000 MINIBUS_PORT_10001 MINIBUS_PORT_10002
export PODMAN_COMPOSE_WARNING_LOGS=false
exec python3 eng/run-integration.py "$@"
