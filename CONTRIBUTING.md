# Contributing

How we work in this repo. This is the contributor front door; the agent contract is
[`AGENTS.md`](AGENTS.md), and the reasoning behind individual decisions lives in
[`documentation/adr/`](documentation/adr/).

This repo ships a **package**, not a deployment, so it has a release ladder. It is independent software, like
the ProjectX client: no other repository gates its work or its releases.

**This copy is a release mirror.** Each release lands on `main` as one snapshot commit of the private
development repository, where the branches, reviews and checks below run
([ADR-0008](documentation/adr/0008-publish-from-the-public-repository.md)).

## Branching model

**All new work branches off `develop`** and PRs back into it — `develop` is the sole integration branch. Changes
then promote up a one-way ladder, and **each step has exactly one allowed source**:

| Target | Allowed source | Exception |
|---|---|---|
| `develop` | any `feature` / `bug` branch | — |
| `staging` | **`develop` only** | state the reason in the PR **and** add the `ladder-exception` label |
| `main` | **`staging` only** | **none** |

The `ladder` check validates the
base/head pair on every PR into `staging` or `main`, and requires the head branch to live in **this** repository
— a fork branch merely *named* `staging` is a different lineage, so fork contributions go to `develop`, which
carries no ladder constraint. The `ladder-exception` label is the escape hatch made explicit and auditable — it
excuses a **branch** deviation into `staging`, never a foreign repository, and deliberately has **no equivalent
for `main`**.

**Never** branch off `main`, and never PR into it from anything but `staging` — release history stays
single-source, so every published package traces back through `staging`. Note the asymmetry: `staging` has an
escape hatch; `main` does not.

The rulesets enforce the merge *method* per rung, which is how the commit-history rules below stop being a
matter of discipline: **`develop` accepts rebase-merge only**, and **`staging` and `main` accept merge commits
only**. A promotion is a merge commit by construction; a feature landing is not.

**`hotfix` is deliberately absent from the table.** A published package cannot be unpublished, so an emergency
fix is a *new version*, not a shortcut through the ladder. Until that route is settled, raise a hotfix on its
issue rather than assuming one.

## Branch naming

Name every working branch:

```
<type>/<work-item-id>_<title>
```

- **`<type>`** — one of **`feature`**, **`bug`**, or **`hotfix`**.
- **`<work-item-id>`** — the tracking **GitHub issue number** (issue-first — the issue exists *before* the branch).
- **`<title>`** — a short, kebab-case summary.

Examples:

```
feature/20_agent-contracts
bug/57_retry-after-http-date
```

## Claiming work — push the branch **before** you start

Sessions run in parallel, so **the branch is the claim**. Create and push it *empty*, before writing anything:

```bash
scripts/claim.sh <issue-id>          # check + worktree + branch + push, in one step
scripts/claim.sh <issue-id> --check  # report only
```

A claim whose branch tip has not moved for **4 hours** is presumed abandoned and is fair game. **Before taking
one over, say so on the issue**, naming the branch.

**A clean `main` is not "nobody started"**: work in review is on a branch, so `scripts/claim.sh` lists the open
PRs as well as the claim branches.

Also delete a branch when your PR merged but the branch outlived it. Auto-delete-on-merge skips a branch that
received a commit after the merge, so a late push leaves the branch alive *and* refreshes its tip — it then looks
actively claimed indefinitely, and the late commit is orphaned onto no PR.

## Issue-first — no orphaned PRs

Every change starts from a **tracking issue** opened *before* the branch/PR; the PR references it (`Closes #N` /
`Related to #N`). A PR here cannot close an issue in another repository — cite one with a fully-qualified
reference (`Related to owner/repo#N`). Populate every field — assignee, milestone, `work:*`
and `Work Estimate` labels. Issues are the cards; a PR is not carded.

**The spec belongs in the issue**, never as a file under `documentation/` — a parallel spec duplicates the
tracker and drifts from it.

## Commits

- **[Conventional Commits](https://www.conventionalcommits.org/)**. Accepted types:
  `build`, `chore`, `ci`, `docs`, `feat`, `fix`, `perf`, `refactor`, `revert`, `style`, `test`.
  The commit *type* drives SemVer.
- AI-authored changes carry **both** trailers, in this exact form:

  ```
  Assisted-by: <tool>
  Co-Authored-By: <assistant> <its noreply address>
  ```

  For example `Assisted-by: Claude Code` and `Co-Authored-By: Claude <noreply@anthropic.com>`. Both, every time.
  **Name the tool, never a model or model ID** (deviation D5 in
  [`engineering-standards.md`](documentation/engineering-standards.md#deviations-from-the-scaffold)). The
  single-trailer and model-parenthetical variants that appear in the sibling repos are drift, not alternatives.
- **Docs move with the code — the same-PR rule:** any change whose behavior, API or configuration a doc
  describes updates **the affected section of that doc, in the same PR** — the PRD's `R-#`, the architecture
  doc, the ADRs, and the library README that ships inside the NuGet package. A PR that drifts is **not done**.

## Pull requests

- Open against **`develop`**; reference the tracking issue with a **plain** `Closes #N` (never backticked — a
  backticked keyword does not bind, and the issue will not auto-close). For an issue in another
  repository, use `Related to owner/repo#N` instead — GitHub will not close it from here.
- **Populate every field — maximal metadata.** Assignee, milestone, `work:*` + `Work Estimate` labels.
- **Reviews submit a verdict.** A reviewer leaves findings as comments and **Approves** or **Requests changes** —
  never a bare comment that leaves the state ambiguous. **Merging stays the maintainer's.**
- **Clean history — rebase-merge with curated commits.** A branch may carry several commits while in progress;
  before merge, interactive-rebase it into units of work — each commit a coherent, Conventional-typed package
  whose message carries the why. Squash-merge is disabled in the repo settings; true merge commits are reserved
  for the `develop → staging → main` promotions, and the rulesets enforce that.
- Before a PR: `dotnet format --verify-no-changes` and unit tests green. **Test-first is the Definition of Done**
  — no new public method without a failing test first.
- **Merge gate.** Rulesets protect `develop`, `staging` and `main`: each requires a pull request and green status
  checks before merge, and blocks force-push and deletion. `ladder` is additionally required on `staging` and
  `main`. Approvals are not required (single operator); the rulesets carry no bypass.

## Releases

**The tag is the version.** No file declares one; `MinVer` derives it from the nearest tag, so drift is not
possible rather than merely discouraged ([ADR-0001](documentation/adr/0001-tag-driven-versioning.md)).

**Packages publish only from this repository**, `adammarquette/MarqSpec.Client.Finnhub`. It is a release
mirror: each release is prepared in a private development repository and lands on `main` here as one snapshot
commit, `release: vX.Y.Z from finnhub-client-internal@<sha>`
([ADR-0008](documentation/adr/0008-publish-from-the-public-repository.md)).

1. **Tag `main`** with the release's version, **`vMAJOR.MINOR.PATCH`** with the `v` prefix, and publish a GitHub
   release from that tag.
2. **The release workflow** waits on the `production` environment approval, then packs, takes the version from
   the tag, and pushes the `.nupkg` and its `.snupkg` to nuget.org. It authenticates with a one-hour key from
   nuget.org Trusted Publishing; no API key is stored
   ([ADR-0002](documentation/adr/0002-nuget-trusted-publishing.md)).

Breaking changes to the public surface need a major bump **and** an ADR, because consumers compile against
this assembly directly.

## Local development

```bash
dotnet format MarqSpec.Client.Finnhub.slnx --verify-no-changes
dotnet test MarqSpec.Client.Finnhub.slnx --filter "Category!=Live"
```

The unit suite stubs the HTTP/websocket transport. The integration suite drives the clients through an in-process
fake Finnhub server, `MarqSpec.Client.Finnhub.FakeServer` (news, company news, quotes and the trade websocket), and
needs **no credentials**. Live-credentialed tests are opt-in
and separately tagged; see the [QA contract](MarqSpec.Client.Finnhub.IntegrationTests/AGENTS.md).
