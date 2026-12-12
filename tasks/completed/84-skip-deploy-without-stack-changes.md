---
title: 'Skip Staging e2e and deploy when nothing that ships changed'
purpose: 'Stop running e2e, a prod deploy and the 15-minute watch for merges that only touch docs, tasks, scripts or workflows.'
description: >-
  Every merge to main runs Staging e2e, deploys prod and watches it for 15
  minutes, even when no shipped file changed. A first Staging job compares the
  commit prod runs (X-App-Version) with the commit CI built, and skips e2e and
  the deploy when no path that ships differs. Deploys anyway when prod's
  version can't be read.
status: 'Done'
---

# Skip Staging e2e and deploy when nothing that ships changed

## TL;DR

**Built 2026-12-08** (branch `feat/84-skip-deploy-without-stack-changes`). The gate script was run locally against prod and the GitHub API; docs-only and test-only diffs come out empty. Left: merge, then the checks in [Testing](#testing) on main.

- Today every push to main runs [staging.yml](../../.github/workflows/staging.yml): e2e against the published images, then [cd.yml](../../.github/workflows/cd.yml) deploys and watches prod for 15 minutes. A PR that only changes `tasks/` or `scripts/` costs about 25 runner minutes, restarts api, web and Keycloak for nothing, and blocks [prod-db.ps1](../../scripts/prod-db.ps1) steps that refuse to run while Staging is in progress.
- A new first job in staging.yml reads the commit prod runs from `X-App-Version` on `/api/health` and runs `git diff` against the newest commit on main that CI built. If none of the paths that ship changed, e2e and the deploy are skipped and the run summary says why.
- Compare with **prod's commit, not the parent commit**. Then a cancelled or skipped run can't lose a change: the next run that deploys still sees it.
- Size S. Owner: Agent.

## Plan

1. **`changes` job in staging.yml**, before `e2e`, running [deploy-gate.sh](../../infrastructure/scripts/deploy-gate.sh). It runs for every CI result, not only success (see step 4):
   - Checkout with `fetch-depth: 0`.
   - **Pick the target commit**: the newest commit on main with a successful CI run (`gh api` on ci.yml's runs, `branch=main`, `status=success`), not `workflow_run.head_sha`. CI runs can finish out of order: if B follows A but B's CI finishes first, B's Staging run waits in the queue (step 4), and A's run then replaces it. Picking the newest green commit means A's run deploys B. Output it as `sha`; `e2e` and `deploy` use `sha-<sha>` instead of `workflow_run.head_sha`. If the lookup fails three times, fall back to `workflow_run.head_sha` with a warning.
   - **Wait for manual deploys**: while a `workflow_dispatch` run of cd.yml is queued or in progress, poll every 30 s, for up to 30 minutes. Otherwise the gate reads the commit prod runs before that deploy, the manual deploy then replaces it, and the skip was based on a commit prod no longer runs. Staging's own deploys don't show up as cd.yml runs (a called workflow runs inside its caller), and step 4 keeps them from overlapping. Poll instead of joining the `production-deploy` concurrency group, so the gate never holds the group that its own `deploy` job then waits for. On timeout, output `deploy=true`.
   - `curl` the public health endpoint (the same URL [watch.mjs](../../infrastructure/scripts/watch.mjs) checks) and read `X-App-Version`.
   - If the target is prod's commit or an ancestor of it (`git merge-base --is-ancestor`), output `deploy=false`: prod already runs it or something newer.
   - Otherwise `git diff --quiet <prod sha> <sha> -- <paths>` with the paths below. Output `deploy=true` if anything differs.
   - Output `deploy=true` as well, with a warning in the summary, when the header is missing, the request fails, or the prod commit isn't in the history (a force push, a manual deploy of a branch). A failed lookup must never block a deploy.
   - Write one line to `$GITHUB_STEP_SUMMARY` either way: "Deploying: api/ changed since sha-abc1234" or "Skipped: nothing that ships changed since sha-abc1234 (prod)".
2. **Paths that ship.** Check each against the Dockerfiles and [deploy.mjs](../../infrastructure/scripts/deploy.mjs) when building:
   - `api/`, except `api/tests/`
   - `infrastructure/aspire/Skoleoverblikket.ServiceDefaults/` ([api/Dockerfile](../../api/Dockerfile) copies it into the API image)
   - `web/`, except `web/tests/`, the Playwright configs and `eslint.config.js`
   - `openapi/` ([web/Dockerfile](../../web/Dockerfile) copies it into the web build)
   - `infrastructure/keycloak/`
   - `infrastructure/docker/docker-compose.prod.yml` (Dokploy reads it from the repo on each deploy)
   - `.github/workflows/ci.yml` (image build args, such as the web image's `VITE_KEYCLOAK_URL`) and the root `.dockerignore`
   - The Postgres and backup-agent images don't count: compose pins them to a sha, so only a change to the compose file deploys them.
3. **`e2e` and `deploy`** both get `if: needs.changes.outputs.deploy == 'true'`. `e2e` gets `needs: [changes]`; `deploy` gets `needs: [e2e, changes]`, so it still waits for `e2e`. When `e2e` is skipped or fails, `deploy` is skipped too, which is what we want.
4. **Serialize Staging runs.** Add a workflow-level `concurrency` to staging.yml with `cancel-in-progress: false`, as cd.yml has. Without it, run A can pass the gate and still be in e2e while run B, which reverts A, compares with prod's old commit, sees no difference and skips; A then deploys and the revert never reaches prod. With it, B's `changes` job starts after A's deploy and compares with A's commit. Use its own group name (for example `staging`), not cd.yml's `production-deploy`: a caller and the reusable workflow it calls must not share a group, or the call waits on its own caller. GitHub keeps only one pending run per group and cancels the older pending one, whichever commit it is for. That can be a run for a failed CI, so every run goes through the gate whatever CI's result, and deploys the newest green commit (step 1), not its own. When CI failed and that lookup fails, the run skips.
5. **prod-db.ps1** needs no change: a skipped run finishes in seconds, so its "Staging in progress" check passes almost at once.
6. **Docs**: one line in [DEPLOYMENT.md](../../docs/DEPLOYMENT.md) where it describes the pipeline, saying which paths deploy and that `cd.yml`'s manual `workflow_dispatch` still deploys any tag.

## Out of scope

- **Skipping the image builds in ci.yml** on such commits. It saves more runner time, but every deploy needs api, web and Keycloak images tagged with its own commit, so the next deploy would have to fall back to an older tag. Worth a separate look if CI minutes become a cost.

## Testing

No tUnit or Playwright tests: it's a workflow ([TESTING.md](../../docs/TESTING.md)). Prove it on main after merging:

- This PR changes a workflow, not a path that ships, so its own Staging run is skipped and the summary shows the prod sha it compared with.
- The next PR that touches `api/` or `web/` runs e2e and deploys as before.

## Done when

- A merge that only touches `tasks/`, `docs/`, `scripts/` or `.github/` gives a Staging run with e2e and the deploy skipped, and the summary says why.
- A merge that touches a path that ships deploys as before.
- An unreadable `X-App-Version` leads to a deploy, not a skip.
