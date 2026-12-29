# ADR-0008 — Packages publish from the public repository; the private one never does

*Written from the private development repository's side: "this repository" below is that one, and the public
repository is this copy.*

**Status:** Accepted (2026-12-09, gh#39)

## Context

This repository, `finnhub-client-internal`, is private. It holds the files of the MarqSpec Anchored Approach that
NOTICE lists as proprietary, alongside the MIT-licensed library. The owner's rule for every MarqSpec client is that
**NuGet packages are published from the public repositories**: a package's repository link should open, its
SourceLink should resolve, and the code a consumer installs should be code they can read.

As built, `release.yml` would publish from wherever a release was published, and ADR-0002's Trusted Publishing
policy named this private repository. Nothing stopped a release created here from pushing to nuget.org.

## Decision

**A public copy, `adammarquette/MarqSpec.Client.Finnhub`, is the only repository that publishes.** This repository
builds, reviews and promotes; the public copy releases.

- **This repository skips the release.** `release.yml`'s `gate` job runs only when
  `github.event.repository.private` is false. `publish` needs `gate`, so it skips too: a release published here
  asks for no approval and mints no credential. The guard is on the repository's visibility, not its name, so the
  same file works unchanged in the public copy.
- **The public copy is a release mirror of `main`.** Each release is one fresh snapshot commit of this repository's
  `main`, built by an export script that stays in this repository.
  It has no `develop` or `staging` and no history from here: internal commits cite private issues and once held
  the proprietary files.
- **The proprietary files never leave.** The export removes every path NOTICE lists, and the public NOTICE has no
  proprietary section. The library, its tests, the fake server, the samples, the docs and the ADRs go public under
  MIT.
- **The tag is still the version** ([ADR-0001](0001-tag-driven-versioning.md)). `v0.1.0` is tagged on this
  repository's `main` (a bare tag, so internal builds stamp the same version) and on the public `main`, where the
  GitHub release that publishes is created.
- **Package metadata points at the public copy.** `RepositoryUrl` and `PackageProjectUrl` name
  `MarqSpec.Client.Finnhub`, and so does ADR-0002's Trusted Publishing policy.
- **CodeQL runs in the public copy**, where code scanning is free. It stays off here while Code Security is off.

## Consequences

- **Two repositories to keep straight.** Development, issues and reviews happen here; the public copy receives
  releases. A public issue or pull request is ported here by hand.
- **The public name was this repository's old name.** GitHub redirects `MarqSpec.Client.Finnhub` here until a
  repository takes that name. Anything still using the old URL then reaches the public copy instead, which has none
  of this history. ~~trading-copilot's submodule uses that URL, so it must be repointed before the public repository
  is created.~~
- ~~**The public docs cite private issues.** `gh#N` links point here and are not readable from outside. They are
  history, not instructions, so they stay.~~ Superseded 2026-12-29: see the decision log.
- **A release has more steps,** all of them the owner's: promote, tag here, export, push the snapshot, tag there,
  publish, approve `production`.

## Alternatives considered

**Make this repository public.** Rejected: it would publish the proprietary files.

**Publish from here and only host the code publicly.** Rejected: it breaks the owner's rule, and the package's
repository link would name a repository nobody else can open.

**Filtered history in the public copy** (`git filter-repo`). Rejected for now: it keeps commit messages that cite
private issues and agent workflow. Snapshots can be replaced by filtered history later without changing how
releases publish.

## Decision log

### Update 2026-12-09

Creating the public repository is no longer gated on trading-copilot. The owner decided that this library is
developed independently, like the ProjectX client (gh#46), and the repointing card gh#43 closed as not planned.
Anything still on the old URL reaches the public copy once it exists; moving off it is that consumer's call. The
decision above stands.

### Update 2026-12-29

The consequence "The public docs cite private issues … so they stay" is superseded (gh#54). A link a public reader
cannot open is a dead end, not history, so the export now turns every link to a repository that is not on
its list of public repositories into its text, rewrites this repository's own URL in examples to the public
copy's, and fails if any other URL to such a repository is left. The issue numbers stay as text. The decision above
stands.
