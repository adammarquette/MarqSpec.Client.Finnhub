# ADR-0003 — One DI extension registers the client, validated at start

**Status:** Accepted (2026-12-08, gh#20). Its "no retry" clause is superseded by
[ADR-0005](0005-rest-resilience-and-errors.md).

## Context

Until gh#20 the library had no registration helper. Each consumer constructed `FinnhubNewsClient`,
`FinnhubMarketDataClient` and `FinnhubQuoteStream` by hand, read the API key however it liked, and found a
missing key only when the first request came back `401`. trading-copilot did this wiring itself, and so would
every other consumer.

The sibling client, MarqSpec.Client.ProjectX, already settled the shape: options bound from one named section,
a flat environment variable for the secret, validation when the host starts, and one `Add…Client` extension.
Two clients in the same family wired two different ways is a cost paid by every consumer that uses both.

## Decision

**`services.AddFinnhubClient(IConfiguration)` is the one supported registration.**

- It binds `FinnhubOptions` from the `Finnhub` section (`FinnhubOptions.SectionName`).
- The API key resolves in this order: the flat `FINNHUB_API_KEY` environment variable, then `Finnhub__ApiKey`,
  then the bound section value. The flat variable wins so a deployment secret beats a stray config value.
- Options are validated with `ValidateOnStart()` through an `IValidateOptions<FinnhubOptions>`, so a host with
  a missing key or a malformed URL fails at start, not on the first request. The constructors validate too,
  for consumers that skip the extension.
- `IFinnhubNewsClient` and `IFinnhubMarketDataClient` are typed `HttpClient` clients from `IHttpClientFactory`.
- `IFinnhubQuoteStream` is a **singleton**: one trade socket per host, so the symbol cap
  (`MaxSubscribedSymbols`) is enforced in one place.
- It registers lifetimes and nothing else. No retry, limit or schedule is added here (the library transmits;
  it does not decide).

## Alternatives considered

**No extension; document the manual wiring.** The status quo. Rejected because the manual wiring is where the
key handling and the missing-key failure drifted per consumer, and because ProjectX already ships the helper.

**An `Action<FinnhubOptions>` overload instead of `IConfiguration`.** Tempting for tests and for hosts without
configuration. Rejected for now to match ProjectX's single entry point; it can be added later without breaking
anyone. Tests use `Options.Create` against the constructors.

**A transient or scoped quote stream.** Rejected: each resolution would open its own socket, and the symbol cap
would no longer be enforced across them.

**Validate lazily on first use only.** Rejected: it moves a configuration error from deploy time to the first
market event, which is the worst time to learn it.

## Consequences

- Breaking for consumers that used the old constructors. ~~trading-copilot needs a follow-up to call
  `AddFinnhubClient`.~~
- A host that registers the client without a key no longer starts. That is the point, and it is called out in
  the package README.
- Consumers wanting other lifetimes construct the types themselves; the extension does not grow options for it.

## Decision log

### Update 2026-12-08

The bullet "No retry, limit or schedule is added here" is superseded by
[ADR-0005](0005-rest-resilience-and-errors.md) (gh#27): `AddFinnhubClient` now puts the standard
resilience handler in front of both REST clients. The rest of this record stands.

### Update 2026-12-09

This library is developed independently, like the ProjectX client: the owner decided that trading-copilot is not
this repository's concern (gh#46). The trading-copilot items struck through in this record are not work this repository
owes; a consumer adopts the change in its own repository. The decision above stands.

### Update 2026-12-29

The quote stream now takes the host's registered `TimeProvider`
(gh#33). Before, `AddFinnhubClient` never
passed one, so a host's clock was ignored. Registering one stays the host's choice.

## Follow-ups

- ~~trading-copilot: replace the hand wiring with `AddFinnhubClient`.~~
