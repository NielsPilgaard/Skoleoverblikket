#!/usr/bin/env bash
# Staging's deploy gate (task 84). Picks the commit to deploy and decides whether anything that
# ships changed since the commit prod runs. Compares with prod, not the parent commit, so a
# skipped or cancelled run can't lose a change. A failed lookup never blocks a deploy.
#
# Env: RUN_SHA and CI_CONCLUSION (the CI run that triggered Staging), HEALTH_URL, GH_TOKEN,
# GITHUB_REPOSITORY. Writes sha and deploy to GITHUB_OUTPUT. Needs a full clone of main.
set -uo pipefail

# Everything that ends up on the server.
paths=(
  # The api image. Its tests don't ship.
  api ':(exclude)api/tests'
  infrastructure/aspire/Skoleoverblikket.ServiceDefaults
  # The web image, which also builds from openapi/. Tests and lint/test configs don't ship.
  web ':(exclude)web/tests' ':(exclude)web/playwright*.config.ts'
  ':(exclude)web/tsconfig.playwright.json' ':(exclude)web/eslint.config.js'
  openapi
  # The site image (marketing site on skoleoverblikket.dk), which also reads web/src/content.
  site
  infrastructure/keycloak
  # Dokploy reads it from the repo on each deploy. Postgres and the backup agent are pinned by
  # sha here, so they deploy only through this file.
  infrastructure/docker/docker-compose.prod.yml
  # Image build args, such as the web image's VITE_KEYCLOAK_URL.
  .github/workflows/ci.yml
  # The build context of every image.
  .dockerignore
)

output() { echo "$1=$2" >> "$GITHUB_OUTPUT"; }
summary() { echo "$1" >> "$GITHUB_STEP_SUMMARY"; }
deploy() { output deploy true; summary "Deploying: $1"; exit 0; }
skip() { output deploy false; summary "Skipped: $1"; exit 0; }
deploy_warn() { echo "::warning title=Deploy gate::$1, so deploying"; deploy "$1"; }
is_sha() { [[ "$1" =~ ^[0-9a-f]{40}$ ]]; }
gh_api() { gh api "repos/$GITHUB_REPOSITORY/actions/workflows/$1" --jq "$2"; }

# Deploy the newest commit on main that CI built, not this run's own. CI runs can finish out of
# order, and Staging's concurrency group may have cancelled a newer run while it was pending.
# Runs for a failed or cancelled CI also get here, so a pending run they replaced isn't lost.
for i in 1 2 3; do
  target=$(gh_api "ci.yml/runs?branch=main&event=push&status=success&per_page=1" \
    '.workflow_runs[0].head_sha // empty' 2>/dev/null || true)
  is_sha "$target" && break
  [ "$i" = 3 ] || sleep 10
done
if [ "$CI_CONCLUSION" != success ]; then
  is_sha "$target" || skip "CI failed for ${RUN_SHA:0:7} and the newest commit CI built couldn't be found."
elif ! is_sha "$target"; then
  echo "::warning title=Deploy gate::couldn't find the newest commit CI built, so using this run's ${RUN_SHA:0:7}"
  target=$RUN_SHA
elif ! git merge-base --is-ancestor "$RUN_SHA" "$target" 2>/dev/null; then
  target=$RUN_SHA
fi
output sha "$target"
short=${target:0:7}

# A manual deploy (workflow_dispatch of cd.yml) would replace the commit read below.
for i in $(seq 60); do
  busy=$(gh_api "cd.yml/runs?event=workflow_dispatch&per_page=20" \
    '[.workflow_runs[] | select(.status != "completed")] | length') \
    || deploy_warn "couldn't check for manual CD runs"
  [ "$busy" = 0 ] && break
  [ "$i" = 60 ] && deploy_warn "a manual CD run was still going after 30 minutes"
  echo "Waiting for $busy manual CD run(s) to finish"
  sleep 30
done

prod=$(curl -sS --max-time 20 -o /dev/null -D - "$HEALTH_URL" | tr -d '\r' \
  | awk -F': ' 'tolower($1) == "x-app-version" { v = $2 } END { print v }') \
  || deploy_warn "couldn't reach $HEALTH_URL"
[[ "$prod" =~ ^[0-9a-f]{7,40}$ ]] || deploy_warn "couldn't read X-App-Version from $HEALTH_URL"
git cat-file -e "$prod^{commit}" 2>/dev/null || deploy_warn "prod's commit ${prod:0:7} isn't in main's history"

git merge-base --is-ancestor "$target" "$prod" \
  && skip "prod already runs ${prod:0:7}, which includes $short."

changed=$(git diff --name-only "$prod" "$target" -- "${paths[@]}") \
  || deploy_warn "git diff ${prod:0:7}..$short failed"
[ -z "$changed" ] && skip "nothing that ships changed between ${prod:0:7} (prod) and $short."
where=$(echo "$changed" | cut -d/ -f1-2 | sort -u | head -5 | paste -sd ' ')
deploy "$where changed since ${prod:0:7} (prod), deploying $short"
