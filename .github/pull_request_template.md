<!--
  Open against `develop`. Populate every field — assignee, milestone, one work:* label, a Work Estimate label.
  Cite the tracking issue with a PLAIN `Closes #N`. An issue in another repository takes a fully-qualified
  `Related to owner/repo#N`.
-->

Closes #

## What changed and why

<!-- The why, not a restatement of the diff. A reviewer reads this to know what question the change answers. -->

## How it was verified

<!-- What you ran, and what it proved. "Tests pass" is not a verification; say which tests and what they cover. -->

- [ ] `dotnet format --verify-no-changes` clean
- [ ] `dotnet build -c Release` clean, warnings-as-errors on
- [ ] Unit tests green
- [ ] Integration tests green against the loopback listener (no credentials required)

## Checklist

- [ ] **Test-first** — the new test failed before the implementation; a bug fix reproduces the bug first
- [ ] **Docs in lockstep** — the affected section of the PRD (`R-#`), architecture doc, ADR, or README is
      updated *in this PR*
- [ ] **No secrets** — nothing logged, nothing tracked, no credential-shaped value in a committed file
- [ ] **Commits** are Conventional and carry both `Assisted-by:` and `Co-Authored-By:` trailers if AI-authored
- [ ] History is curated into units of work (this repo rebase-merges; squash is disabled)

## Public surface

- [ ] No breaking change to the public API — **or** a major version bump and an ADR accompany it, because
      consumers compile against this assembly directly.
