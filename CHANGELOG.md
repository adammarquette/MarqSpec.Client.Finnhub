# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> **How this file is maintained.** The version comes from the git tag, not from a file
> ([ADR-0001](documentation/adr/0001-tag-driven-versioning.md)), so this changelog is the only thing here that
> can go stale. Its entry moves in the **release-prep PR into `develop`**, before promotion, not after the
> release: the promotion PRs' head is `develop` itself, so they cannot carry an edit.

## [Unreleased]

## [0.2.0] - 2026-12-29

### Added
- `RetryOptions.TotalTimeout` (default 30 s, at most one day), the longest a REST call may take, retries included,
  which used to be fixed at 30 s (gh#31).
- `WebSocketOptions.MaxMessageSize` (default 1 MiB), validated on start, and a
  `ClientWebSocketTransport(WebSocketOptions)` constructor that takes it with `CloseTimeout`. A websocket message
  past the cap is treated as a drop: the socket closes with `MessageTooBig` (sent within `CloseTimeout`) and the
  stream reconnects with the usual backoff, reporting the limit but never the payload (gh#33).

### Changed
- **Breaking:** start-up now fails, naming both values, unless one attempt (10 s) plus `RetryOptions.MaxDelay` is
  less than `RetryOptions.TotalTimeout`, so that a retry at the longest wait always fits (gh#31). With the default
  `TotalTimeout` of 30 s, a `MaxDelay` of 20 s or more is refused. Such a setup worked in 0.1.0 when the failing
  attempt answered quickly, as a 429 usually does, and lost its retry only when that attempt was slow. To keep it,
  set `TotalTimeout` above `MaxDelay` plus 10 s.
- `Microsoft.Extensions.Http.Resilience` moves from 10.11.1 to 11.1.0, its latest release and the only one
  Microsoft supports. Its `net10.0` build depends on the same 10.0.x runtime packages as before, so the package
  still pulls nothing from .NET 11; the standard pipeline's defaults are unchanged. It brings Polly 8.7.0 (was
  8.4.2) and one new package, `Microsoft.Extensions.Compliance.Redaction` (gh#66).

### Fixed
- The quote stream keeps the reconnect and close settings it was built with. An edit to the live
  `WebSocketOptions` afterwards, even an invalid one, used to reach the next reconnect and could end the read
  (gh#62).
- The REST retry policy reads a date-form `Retry-After` against the host's registered `TimeProvider`, or the system
  clock, instead of always the system clock (gh#31).
- `AddFinnhubClient` hands the quote stream the host's registered `TimeProvider`, instead of always using the
  system clock. It still registers none itself (gh#33).

## [0.1.0] - 2026-12-29

### Changed
- Releases publish from the public copy, `adammarquette/MarqSpec.Client.Finnhub`, and the package's repository
  and project links point at it; a release on the private repository publishes nothing (ADR-0008, gh#39).
- **Breaking:** `FinnhubQuote` gains `Change` and `PercentChange` (Finnhub's `d` and `dp`, nullable) after
  `Current`, so its positional constructor changes. `GetQuoteAsync` returns `FinnhubQuote?`: `null` when Finnhub
  has no quote for the symbol, where it used to return a zero price stamped 1970-01-01 (gh#34).
- **Breaking:** `FinnhubTrade` gains `Conditions`, Finnhub's trade-condition codes (`c`), and compares them by
  content; the four-argument constructor remains (gh#34).
- **Breaking:** REST failures throw `FinnhubApiException` (with `StatusCode`, `null` when no answer arrived)
  instead of `HttpRequestException`. `FinnhubRateLimitException` now derives from it and is thrown for HTTP 429 on
  news as well as quotes; a date-form `Retry-After` is read too (gh#27).
- REST endpoints are a Refit interface over the typed `HttpClient` (ADR-0004); `AddFinnhubClient` puts the
  standard resilience handler in front of both REST clients, retrying transient failures and honouring
  `Retry-After` up to `RetryOptions.MaxDelay` (ADR-0005, gh#27).
- **Breaking:** types moved into ProjectX-style namespaces (`Api.Models`, `Configuration`, `Exceptions`,
  `WebSocket`); the REST clients stay in the root namespace. Constructors now take `IOptions<FinnhubOptions>` and
  `ILogger<T>`, and `FinnhubOptions.ApiKey` is a non-null `string` (gh#20).
- The package README is now the consumer guide beside the library (`MarqSpec.Client.Finnhub/README.md`).
- **Breaking:** `IFinnhubQuoteStream` is also `IAsyncDisposable` and gains `ConnectionStatus`,
  `ConnectionStatusChanged` and `ErrorReceived`; `IFinnhubWebSocket` gains `CloseAsync` (gh#25).
- The trade stream reconnects with exponential backoff (1 s doubling to 30 s, configurable under
  `Finnhub:WebSocketOptions`; only a trade or a ping resets it) and no longer ends when a reconnect fails; it closes
  with a close frame when its reader stops, and disposing the stream ends a read that is waiting out a backoff
  (gh#25, ADR-0006).

### Added
- `MarqSpec.Client.Finnhub.Samples`, a console app that calls every client through `AddFinnhubClient`, with an
  `appsettings.example.json` showing each option at its default and no key. Not part of the package (gh#37).
- `IFinnhubNewsClient.GetCompanyNewsAsync(symbol, from, to)` for `/company-news` (R-2), and a
  `GetMarketNewsAsync(category, minId)` overload that asks only for news after a given article id (gh#34).
- `FinnhubApiException`, and `FinnhubOptions.RetryOptions` (`MaxRetries` 3, `InitialDelay` 1 s, `MaxDelay` 10 s),
  bound from `Finnhub:RetryOptions` and validated on start (gh#27).
- Test tiers: an in-process fake Finnhub server (`MarqSpec.Client.Finnhub.FakeServer`: news, company news and quote REST, the
  trade websocket) that the integration tests drive the clients through, and an opt-in live tier
  (`[LiveFinnhubFact]`) that runs only when an API key is set. Test-only; nothing in the package changes (gh#26).
- `services.AddFinnhubClient(IConfiguration)`: binds the `Finnhub` section, reads the key from
  `FINNHUB_API_KEY` / `Finnhub__ApiKey`, validates on start, registers the typed REST clients and a singleton
  quote stream (gh#20).
- `FinnhubOptions.SectionName`, `FinnhubOptions.Validate()` (key, URLs and symbol cap), structured logging in the
  clients and the stream (never the token or the websocket connect URI) (gh#20).
- Repo-template backfill: agent contracts, CONTRIBUTING, central package management, MinVer, and the CI /
  branch-policy / release workflow set (trading-copilot#1168, of #701).

### Fixed
- The websocket transport no longer corrupts a UTF-8 character split across receive chunks (gh#25).
- Finnhub error frames are raised as `ErrorReceived` and logged instead of dropped (gh#25).
- Subscribe and unsubscribe can no longer send on a socket that a reconnect is replacing (gh#25).

### Security
- Refit moves from 18.0.0 to 18.2.1, which fixes GHSA-9j67-h845-c745, where a route parameter could change which
  path a request goes to. This library's endpoints take no route parameters, but the package no longer depends on
  an affected version (gh#49).

[Unreleased]: https://github.com/adammarquette/MarqSpec.Client.Finnhub/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/adammarquette/MarqSpec.Client.Finnhub/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/adammarquette/MarqSpec.Client.Finnhub/releases/tag/v0.1.0
