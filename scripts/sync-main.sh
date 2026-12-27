#!/usr/bin/env bash
# Run after review, validation and local commit. Never stage files or rewrite history.
set +x
set -euo pipefail
cd "$(dirname "$0")/.."
url=https://github.com/chenrui1996/WES.Master.git
[[ $(git branch --show-current) == main && -z $(git status --porcelain) ]] || {
    echo 'Commit reviewed work on main and clean the worktree first.' >&2; exit 2;
}
[[ $(git remote get-url --all origin) == "$url" && $(git remote get-url --push --all origin) == "$url" ]] || {
    echo 'Unexpected fetch or push URL.' >&2; exit 2;
}
export GIT_TERMINAL_PROMPT=0
opts=()
if [[ -n ${WES_GITHUB_TOKEN:-} ]]; then
    opts=(-c credential.helper= -c 'credential.helper=!f() { if [ "$1" = get ]; then printf "username=x-access-token\npassword=%s\n" "$WES_GITHUB_TOKEN"; fi; }; f')
fi
git "${opts[@]}" fetch origin refs/heads/main
sha=$(git rev-parse HEAD)
git merge-base --is-ancestor FETCH_HEAD "$sha" || {
    echo 'Remote changed. Merge origin/main, review and repeat tests.' >&2; exit 3;
}
git diff --check FETCH_HEAD "$sha"
git "${opts[@]}" push origin "$sha:refs/heads/main"
tip=$(git "${opts[@]}" ls-remote --exit-code origin refs/heads/main)
[[ ${tip%%[[:space:]]*} == "$sha" ]] || { echo 'Remote tip changed; verify before continuing.' >&2; exit 4; }
echo "Verified main $sha"
