#!/usr/bin/env bash
# Bash on Linux. Run in a trusted checkout with Node 24 and Docker available.
set -euo pipefail
cd "$(dirname "$0")/.."
unset GH_TOKEN GITHUB_TOKEN WES_GITHUB_TOKEN
[[ $(node -p 'process.versions.node.split(".")[0]') == 24 ]] || { echo "Node 24 required" >&2; exit 1; }
version=$(node -p 'require("./global.json").sdk.version')
if ! dotnet --version >/dev/null 2>&1; then
    [[ $(uname -sm) == 'Linux x86_64' && $version == 10.0.103 ]] || { echo "Install SDK $version" >&2; exit 1; }
    cache="${XDG_CACHE_HOME:-$HOME/.cache}/wes"
    sdk="$cache/dotnet-$version"
    if [[ ! -x $sdk/dotnet ]]; then
        mkdir -p "$cache"
        stage=$(mktemp -d "$cache/sdk.XXXXXXXX")
        trap 'rm -rf -- "$stage"' EXIT
        curl -fsSL --retry 3 "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-linux-x64.tar.gz" -o "$stage/sdk.tgz"
        echo "bab94f13c57b2ac821d4924fe66084be9b44c41761ff7ff64522c8f7aba345659d31258401dcec31cc3cf6ccae1d012623075aca1c9b9165bcfe5ba9abda1c0c  $stage/sdk.tgz" | sha512sum --check -
        mkdir "$stage/sdk"
        tar xzf "$stage/sdk.tgz" -C "$stage/sdk"
        mv -T "$stage/sdk" "$sdk"
        rm -- "$stage/sdk.tgz"
    fi
    export DOTNET_ROOT="$sdk" PATH="$sdk:$PATH"
fi
dotnet --version
case "${1:-all}" in
    backend|all)
        dotnet restore WES.slnx --locked-mode
        dotnet build WES.slnx -c Release --no-restore -m:1
        for project in Architecture Route; do
            dotnet test "tests/$project" -c Release --no-build --no-restore
        done ;;
    mysql|web) ;;
    *) echo 'Expected backend, web, mysql or all' >&2; exit 2 ;;
esac
if [[ ${1:-all} == web || ${1:-all} == all ]]; then
    (cd clients/ops-web && npm ci --no-audit --no-fund && npm test -- --maxWorkers=1 && npm run build)
fi
if [[ ${1:-all} == mysql || ${1:-all} == all ]]; then
    bash scripts/check-isolated.sh --smoke
fi
