# Architecture Decision Records

Why the library is the way it is. **Never read the folder** — resolve the ADR number you need and open that
one.

## How these are written

Nygard form: **Context · Decision · Alternatives considered · Consequences · Follow-ups**, filename
`NNNN-slug.md`.

- Once **Accepted**, the *decision* is immutable. A later ADR **supersedes** it; nothing is rewritten in place.
- A record is a living trail: extend it with dated `## Update` entries under a `## Decision log`, oldest first.
- **`## Follow-ups` stays last.**
- Supersession is cross-linked in **both** directions in the Status column below.
- What must never change is the reasoning. Structural housekeeping that preserves every word is fine.

An ADR is warranted when a choice constrains future work, when a reasonable engineer would ask "why not the
obvious thing", or when a change would break a consumer. Routine implementation does not need one.

**Write the alternatives you actually rejected, and why.** An ADR whose "alternatives considered" is
retrospective justification is a press release. The useful ones name the option that was genuinely tempting.

## Index

| ADR | Title | Status |
|---|---|---|
| [0001](0001-tag-driven-versioning.md) | The git tag is the version | Accepted |
| [0002](0002-nuget-trusted-publishing.md) | Publish to nuget.org with Trusted Publishing, not a stored API key | Accepted |
| [0003](0003-di-registration.md) | One DI extension registers the client, validated at start | Accepted; "no retry" clause superseded by [0005](0005-rest-resilience-and-errors.md) |
| [0004](0004-refit-rest-transport.md) | REST endpoints are declared with Refit | Accepted |
| [0005](0005-rest-resilience-and-errors.md) | Transient REST failures are retried; what is left surfaces as `FinnhubApiException` | Accepted; supersedes the "no retry" clause of [0003](0003-di-registration.md) |
| [0006](0006-websocket-reconnect-policy.md) | The trade stream reconnects itself, with backoff, and reports what it is doing | Accepted |
| [0007](0007-no-quote-is-null.md) | A symbol Finnhub has no quote for is `null`, not an error and not a zero price | Accepted |
| [0008](0008-publish-from-the-public-repository.md) | Packages publish from the public repository; the private one never does | Accepted |

*Adding a record? Add its row here in the same PR, and a routing entry in [`../README.md`](../README.md) if
the corpus shape changes.*
