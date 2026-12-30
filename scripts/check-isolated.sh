#!/usr/bin/env bash
set +x
set -euo pipefail
(( $# <= 1 )) || exit 2
cd "$(dirname "$0")/.."
parent=$(dirname "$(pwd -P)")
[[ $parent != *.worktrees ]] || { echo "Use a standalone checkout" >&2; exit 2; }
root="$parent/Seven.Master"
api="$root/Seven.Net8/Seven.WebApi"
config="$api/appsettings.json"
container=
cleanup() {
    if [[ -n $container ]]; then docker rm -fv "$container" >/dev/null || echo "Container cleanup failed" >&2; fi
    rm -f -- "$config"
    rmdir "$api" "$root/Seven.Net8" "$root" 2>/dev/null || true
}
mkdir -m 700 "$root" || { echo "Refusing to use existing sibling configuration" >&2; exit 2; }
trap cleanup EXIT
trap 'exit 130' INT TERM
mkdir -p "$api"
password=$(openssl rand -hex 24)
container=$(MYSQL_PASSWORD="$password" docker run -d -p 127.0.0.1::3306 \
    -e MYSQL_RANDOM_ROOT_PASSWORD=yes -e MYSQL_DATABASE=wes_test -e MYSQL_USER=wes_runner \
    -e MYSQL_PASSWORD mysql:8.4)
port=$(docker port "$container" 3306/tcp)
[[ $port =~ ^127\.0\.0\.1:([0-9]+)$ ]] || exit 1
(umask 077
 printf '{"Database":{"ConnectionString":"Server=127.0.0.1;Port=%s;Database=wes_test;User ID=wes_runner;Password=%s;SslMode=Required;"}}' \
    "${port##*:}" "$password" >"$config")
unset password
for attempt in {1..120}; do
    if docker exec "$container" sh -c 'MYSQL_PWD="$MYSQL_PASSWORD" mysql -h127.0.0.1 -uwes_runner wes_test -e "SELECT 1"' >/dev/null 2>&1; then break; fi
    (( attempt < 120 )) || { echo "MySQL unavailable" >&2; exit 1; }
    sleep 1
done
dotnet restore WES.slnx --locked-mode
if [[ ${1:-} == --smoke || ${1:-} == --route ]]; then
    dotnet test tests/Persistence -c Release --no-restore -m:1 \
        --filter 'FullyQualifiedName~MySqlConnectivityTests|FullyQualifiedName~MySqlConnectionGuardTests|FullyQualifiedName~MySqlSourceTests'
    if [[ $1 == --route ]]; then
        dotnet test tests/Persistence -c Release --no-build --no-restore -m:1 \
            --filter 'FullyQualifiedName~RouteReservationTests'
    fi
    exit 0
fi
dotnet build WES.slnx -c Release --no-restore
(
    cd clients/ops-web
    npm ci
    npm test -- --maxWorkers=1
    npm run build
    npx playwright install chromium --only-shell
)
args=()
if (( $# )); then args=(--filter "$1"); fi
dotnet test WES.slnx -c Release --no-build --no-restore -m:1 "${args[@]}"
