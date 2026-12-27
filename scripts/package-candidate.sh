#!/usr/bin/env bash
# Package the outputs of a successful cloud-check in the same clean checkout.
set -euo pipefail
unset WES_GITHUB_TOKEN GH_TOKEN GITHUB_TOKEN
cd "$(dirname "$0")/.."
[[ -z $(git status --porcelain) ]] || { echo 'Clean checkout required' >&2; exit 1; }
if ! dotnet --version >/dev/null 2>&1; then
    export DOTNET_ROOT="${XDG_CACHE_HOME:-$HOME/.cache}/wes/dotnet-$(node -p 'require("./global.json").sdk.version')"
    export PATH="$DOTNET_ROOT:$PATH"
fi
dest=${1:?Provide a new output directory outside the repository}
test -s clients/ops-web/dist/index.html
mkdir "$dest"
git rev-parse HEAD >"$dest/revision.txt"
dotnet publish src/Host/Wes.Host.csproj -c Release --no-build --no-restore --no-self-contained -p:UseAppHost=false -o "$dest/host"
cp -R clients/ops-web/dist "$dest/web"
node scripts/check-candidate.mjs "$dest" "$(git rev-parse HEAD)"
