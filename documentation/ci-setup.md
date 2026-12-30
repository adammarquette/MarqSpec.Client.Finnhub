# CI setup

How GitHub Actions and the repository settings gate this project. [`pr-workflow.md`](../CONTRIBUTING.md) owns the
workflow and the branch rules; this file owns **the jobs, what each gates, and how review verdicts are posted
and read**. Whoever changes a workflow updates this file in the same PR.

## 1. Workflows

| Workflow | Runs on | Jobs | Gates |
|---|---|---|---|
| [`ci.yml`](../.github/workflows/ci.yml) | Every PR into, and push to, `develop`, `staging` or `main` | The repository's own .NET pipeline on the root `MarqSpec.Client.Finnhub.slnx`: doc links → `dotnet format --verify-no-changes` → build with warnings as errors → unit tests → loopback integration tests (no credentials) → coverage floor → pack. Owned by [`platform.md`](agents/platform.md) | Its jobs are the .NET gates on `develop` |
| [`pr.yml`](../.github/workflows/pr.yml) | Every PR; push to `develop` | `Script tests`: `scripts/tests/*.test.sh` (the repository scripts' own tests). The scaffold's .NET build job and its `scripts/check-versions.sh` step are left out, because `ci.yml` already builds the root solution and MinVer sets the version (deviations D2 and D3 in [`engineering-standards.md`](engineering-standards.md#deviations-from-the-scaffold)) | Any failing test fails the job |
| [`pr.yml`](../.github/workflows/pr.yml) `PR hygiene` job | Every PR (not a push) | [`scripts/check-pr-hygiene.sh`](../scripts/check-pr-hygiene.sh): on a PR into `develop`, the head branch is `<type>/<id>_<slug>` (`feature` or `bug`, as `scripts/claim.sh` makes it; `dependabot/` and `renovate/` exempt, and `claude/` exempt from the name rule only, [deviation D7](engineering-standards.md#deviations-from-the-scaffold)), the body links an issue (`Closes #N` or `Related to #N`) and has an `Assisted-by:` line when any commit carries that trailer; on every PR, no commit is an unfolded `fixup!`, `squash!` or `amend!`, and no tracked file holds an unfilled scaffold placeholder outside a code span or fence. Leftover guide comments are `::warning::` annotations only. The body is read live, so after fixing it re-run the job (`gh run rerun <run-id> --failed`) | Fails the job on any finding. Not a required status check until it is added to the `develop` ruleset (§2) |
| [`docs.yml`](../.github/workflows/docs.yml) | Every PR; push to `develop`, `staging`, `main` | `Docs check`: `scripts/check-docs.py`. The scaffold's lychee link check is left out, because `ci.yml`'s `docs` job already runs `scripts/check-doc-links.sh` | Fails on an ID cited but defined nowhere, or a project addendum or subfolder `AGENTS.md` that relaxes a *Never overridable* rule; its warnings pass |

A newer push to a PR cancels that PR's older `pr.yml` run (`cancel-in-progress` holds only for `pull_request`
events). A push to `develop` is a concurrency group of its own (its commit SHA), so it never cancels another and
is never cancelled: a group holds one running and one pending run, and a newly queued run cancels the pending one
whatever `cancel-in-progress` says. Merges close together each get a complete run, so a failure on `develop`
cannot hide behind a cancelled one.

**Not built yet:** the license check (§2), the `NU190x` suppression guard and the evaluated-value check (`dotnet msbuild -getProperty:`) over `Directory.Build.props` (§2), secret detection and SAST scans (§10), the
interface-catalogue test (§4.5, §10), the diagnostic-log scan (§7), the anchored-citation check (§17) and the
pack check (§10), all in [`engineering-standards.md`](engineering-standards.md). Until each exists, the reviewer
checks it by hand, and the author runs its equivalent locally where one exists and names it in the PR
description.

## 2. What gates a merge

| Branch | Required before merge |
|---|---|
| `develop` | A PR with 1 approval and the required status checks of [`ci.yml`](../.github/workflows/ci.yml) and **`Docs check`** ([`docs.yml`](../.github/workflows/docs.yml)) green; rebase merge intended, squash allowed but discouraged, never a merge commit |
| `staging` | A PR with 1 approval and a successful deployment to the `staging` environment (the release PR's `candidate` and `integration` jobs; `integration` alone with no `Dockerfile`; no deployment is required when the repository has no `.github/workflows/staging.yml`). Merge commits only (a release PR must not be rebased). No required status checks yet |
| `main` | A PR with 1 approval and a code-owner review ([`CODEOWNERS`](../.github/CODEOWNERS)); merge commits only; signed commits — GitHub signs the merge commits it creates |

**All three rulesets let the repository admin role bypass them, for pull requests only**, because the
maintainer is the only collaborator and cannot approve their own PRs. The maintainer bypasses only after an
approving verdict on the current head and green required checks
([`pr-workflow.md`](../CONTRIBUTING.md) *Merging as the sole maintainer*). **Auto-merge is off.** A feature branch
that has fallen behind `develop` is updated by rebase (`gh pr update-branch --rebase`), never by merging
`develop` into it. `staging` and `main` allow merge commits only.

**`main`, not `master`** (deviation D1 in [`engineering-standards.md`](engineering-standards.md#deviations-from-the-scaffold)): this repository's production branch is `main`, and the rulesets as configured today are the ones [`CONTRIBUTING.md`](../CONTRIBUTING.md) and [ADR-0001](adr/0001-tag-driven-versioning.md) describe. Where this table and those differ, they win.

**Making `PR hygiene` required.** The job reports a status check named `PR hygiene` on every PR, and nothing
requires it yet. To make it block merges into `develop`, add `PR hygiene` to the `develop` ruleset's required
status checks (*Settings → Rules → Rulesets → develop → Require status checks to pass*), then record it in the
table above and in [`pr-workflow.md`](../CONTRIBUTING.md) *Branches and merging*. On a push to `develop` the job is
skipped, which a required check accepts.

The live rules are in the repository's rulesets; [`pr-workflow.md`](../CONTRIBUTING.md) *Branches and merging*
records them and how to re-verify them.

## 3. Review verdicts

Reviews, verdicts and merges happen in the private development repository, with tooling this copy does not
ship. This copy takes one snapshot commit per release
([ADR-0008](adr/0008-publish-from-the-public-repository.md)).

## 4. Environments and secrets

**One environment, `production`, on the public copy only:** [`release.yml`](../.github/workflows/release.yml)'s
`gate` job waits on it, so the maintainer approves every publish, and `publish` authenticates to nuget.org through
Trusted Publishing with the `NUGET_USER` secret (ADR-0002, ADR-0008). Nothing deploys: re-running the scaffold
with `--profile core` would add `staging.yml`, `production.yml` and the promote, deploy and smoke-check scripts.
Every other workflow uses only the built-in `GITHUB_TOKEN`,
read-only.
A test that needs a new environment variable needs a matching GitHub Actions secret or variable, and a job's
`env:` that passes it on: both are a Platform item, and the item whose test needs them is **Blocked by** it.

**One link checker, in `ci.yml`.** The scaffold's `docs.yml` also runs lychee over the Markdown. Here `ci.yml`'s
`docs` job already fails on a dead relative link with [`scripts/check-doc-links.sh`](../scripts/check-doc-links.sh),
so `docs.yml` keeps only `scripts/check-docs.py`, the check the scaffold's contracts and addenda rely on
(deviation D6 in [`engineering-standards.md`](engineering-standards.md#deviations-from-the-scaffold)). That script
resolves a link's file but **not its `#anchor`**, so a broken in-page anchor passes CI: check anchors by hand, or
teach the script them in a follow-up. A re-run of the scaffold's `sync.py` that brings lychee back is to be
reverted.

**No `check-versions.sh` here.** The scaffold's one-`<Version>` check is left out: the version comes from the `v*` git tag through MinVer ([ADR-0001](adr/0001-tag-driven-versioning.md); deviation D3 in [`engineering-standards.md`](engineering-standards.md#deviations-from-the-scaffold)), so no file carries a version to check.

## 5. Reproducing a job locally

Each command below is a separate check: run them one at a time. Pasted as one block, a failing command does not
stop the ones after it, and its failure scrolls past.


```bash
bash scripts/check-pr-hygiene.sh                              # branch, fixup! commits, placeholders; PR_NUMBER=<N> adds the body
(for t in scripts/tests/*.test.sh; do bash "$t" || { echo "FAILED: $t"; exit 1; }; done)   # the scripts' own tests
bash scripts/check-doc-links.sh                               # the link check (ci.yml's docs job)
python scripts/check-docs.py . --strict                       # IDs and citations; CI runs it without --strict
```


The scripts' own tests (`scripts/tests/*.test.sh`) need `bash` and `jq`, and nothing else: their `gh`, `docker` and
`curl` are stubs, defined inside each test as exported shell functions so that a case starts as few processes as
possible. Starting a process costs a fraction of a second under Git Bash on Windows, so the biggest tests can still take minutes there, against seconds on Linux. If a run
there is too slow, run the loop in WSL, from the repository folder:

```bash
wsl bash -c 'for t in scripts/tests/*.test.sh; do bash "$t" || { echo "FAILED: $t"; exit 1; }; done'
```

or leave it to CI: both give the same result. A new test stubs the same way, never with an executable on `PATH`.
