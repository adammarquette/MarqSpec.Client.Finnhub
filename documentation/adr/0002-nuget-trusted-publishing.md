# ADR-0002 — Publish to nuget.org with Trusted Publishing, not a stored API key

**Status:** Accepted (2026-12-08, gh#19)

## Context

`release.yml` was written to push with `secrets.NUGET_API_KEY`, a long-lived nuget.org API key stored as a
repository secret. This package has never been released, so no key has been used yet, but the design has two
known failure modes, both seen in MarqSpec.Client.ProjectX (its ADR-0013):

- **Silent expiry.** ProjectX's approved `v3.0.1` release failed at the push with `403 (The specified API key has
  expired)`. Nothing in the repository could have warned about it: the expiry lived only in the nuget.org console.
- **A standing credential.** Anyone who can exfiltrate a repository secret can publish under the package ID until
  the key is revoked. The repository's agent contract treats it as public (root `AGENTS.md`), whatever its
  current visibility.

nuget.org **Trusted Publishing** removes the stored key. The publish job presents its GitHub OIDC token to
nuget.org through `NuGet/login@v1`, and nuget.org returns an API key that is valid for **one hour**. Each OIDC token
buys exactly one key.

## Decision

**The release workflow obtains a short-lived key with `NuGet/login@v1` immediately before the push.** It stores no
nuget.org API key. This mirrors ProjectX ADR-0013 so the two client libraries release the same way.

- The `publish` job declares `permissions: id-token: write` (plus `contents: read`). No other job in any workflow
  gets `id-token`.
- The login step runs **after** build, test and pack, directly before `dotnet nuget push`, so the one-hour key is
  never alive during the long steps.
- `NuGet/login@v1` takes `user`: the nuget.org **profile name**, not an email. It is read from the repository
  secret `NUGET_USER` (not sensitive, but the NuGet docs recommend a secret), and the job fails fast if that is
  empty.
- One `dotnet nuget push "./artifacts/*.nupkg"` pushes the `.nupkg` and, alongside it, the `.snupkg`, with the
  same temporary key.
- The `production` environment approval on the `gate` job is unchanged. A published package cannot be
  unpublished, so the human gate stays in front of the credential, not behind it.

### Console-only configuration (recorded here; it cannot live in `scripts/bootstrap.sh`)

**nuget.org policy.** Created by the package owner on nuget.org: username → **Trusted Publishing** → add a policy.

| Field | Value |
|---|---|
| Repository Owner | `adammarquette` |
| Repository | `MarqSpec.Client.Finnhub`, the public copy. Not `finnhub-client-internal`: packages publish only from the public repository ([ADR-0008](0008-publish-from-the-public-repository.md)) |
| Workflow File | `release.yml` (file name only, no `.github/workflows/` path) |
| Environment | *empty*. The `publish` job does not run in an environment; only `gate` does |

The Owner and Repository fields must match where the **publishing** repository lives **at publish time**. If it is
renamed or moved, update the policy and this table in the same change. The package ID stays `MarqSpec.Client.Finnhub`;
the policy binds the publishing repository, not the package name.

A new policy may start **pending activation** for 7 days. If nothing publishes in that window it goes inactive and
can be restarted from the console. The first successful publish binds it to the repository's and owner's GitHub IDs
and makes it permanent.

**Repository secret.** `NUGET_USER` = the nuget.org profile name of the package owner, set on the public
repository, where `release.yml` runs.

## Consequences

- **No credential to rotate, and no expiry to miss.**
- **Renaming `release.yml` breaks publishing.** The policy names the file. Rename both, or neither.
- **Publishing from a fork or another workflow is refused by construction.** The OIDC token names this repository
  and this workflow file.
- **The first release (`v0.1.0`) is also the policy's first use.** Create the policy close to that release so it
  does not lapse from pending to inactive first.
- `NUGET_API_KEY` is no longer read. If one was ever stored in this repository's secrets, delete it and revoke the
  key on nuget.org.

## Alternatives considered

**Keep a stored key and rotate it on a calendar.** Rejected: it keeps the standing credential and turns an expiry
into a recurring manual chore that fails silently when missed, as ProjectX showed.

**Merge `gate` into `publish`, give that job `environment: production`, and bind the policy to the environment.**
Tighter, and available: a job that references an environment with required reviewers does not start until it is
approved, so the merged job would still build only after approval and the policy could require
`Environment = production`. **Deferred, not rejected:** keeping the same release structure as ProjectX means one
pattern to reason about across both libraries, and the repository-plus-workflow binding already excludes every
other publisher. Adopting it later is a workflow edit plus the policy's Environment field; it is worth doing if any
other workflow ever gains `id-token`.

## Follow-ups

- Package owner creates the nuget.org policy and the `NUGET_USER` secret **on the public repository** before
  `v0.1.0` ([ADR-0008](0008-publish-from-the-public-repository.md)).
