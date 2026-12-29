# PRD — MarqSpec.Client.Finnhub

**Status: news REST (market and company news) and the market-data surface have shipped.**
Tracking issues: `trading-copilot#383` (scaffold),
`adammarquette/trading-copilot#439` (news flow),
`adammarquette/trading-copilot#495` (market-data),
`adammarquette/trading-copilot#1168` (repo-template backfill, of
`adammarquette/trading-copilot#701`).

Ids are appended, never renumbered.

## Purpose

A typed, async .NET client for **Finnhub's news REST API** and **equities/indices market-data**. Data-only: it
fetches news and prices; it never trades. It is independent software, like [`MarqSpec.Client.ProjectX`](https://github.com/adammarquette/MarqSpec.Client.ProjectX): any .NET
application can use it as a news source or an equities/indices price feed.

## Scope

- **News.** `GET /news?category=general[&minId=]` (market news) and `GET /company-news?symbol=&from=&to=`
  (per-symbol news, **R-2**).
- **Market data.** Quote REST snapshot and a trade websocket for equities/indices (SPY, QQQ, …) used as
  cross-asset context. Shipped with adammarquette/trading-copilot#495.
- **Read-only.** No mutating calls exist on this surface, and none may be added.
- **Typed payloads.** Each endpoint returns strongly-typed records mirroring Finnhub's JSON — the consumer's
  adapter maps them to its venue-neutral types; this client does no normalization or dedup of its own.

## Non-goals

- Order placement, accounts, positions — this is a data source, not an execution venue.
- Dedup / relevance / storage — those belong to the consumer, not the client.
- Sharing a public interface with the ProjectX / Tiingo clients — the venue-neutral symmetry lives in the
  consumer's seams. Parallel in convention, distinct in signatures.

## Requirements

- **R-1 News REST.** `GetMarketNewsAsync` fetches general market news over REST, optionally only after a given
  article id (`minId`, gh#34). Shipped.
- **R-2 Company news.** `GetCompanyNewsAsync(symbol, from, to)` fetches one symbol's news over an inclusive
  `DateOnly` range, sent as `yyyy-MM-dd`. Shipped (gh#34).
- **R-3 Market-data snapshot.** `GetQuoteAsync` returns a typed quote, change and percent change included, or
  `null` when Finnhub has no quote for the symbol. Shipped (adammarquette/trading-copilot#495, gh#34).
- **R-4 Trade stream.** `FinnhubQuoteStream` over `IFinnhubWebSocket` delivers trades, with their condition
  codes. Shipped (adammarquette/trading-copilot#495). It
  reconnects with exponential backoff until its reader cancels, re-subscribes the symbol set, surfaces Finnhub
  error frames and connection status as events, and closes with a close frame
  (gh#25, ADR-0006).
- **R-5 Read-only.** The public surface exposes no mutating HTTP verb and no order/account type.
- **R-6 Typed payloads.** Records mirror Finnhub's JSON; the consumer normalizes.
- **R-7 net10.0, async, injected transport.** `CancellationToken` on every public async method; `HttpClient`
  injected (not newed); JSON via `System.Text.Json`.
- **R-8 Auth from configuration.** The API token is supplied by the caller (`FinnhubOptions`), sourced from the
  consumer's config/environment: `FINNHUB_API_KEY`, then `Finnhub__ApiKey`, then the `Finnhub` section
  (`AddFinnhubClient`, gh#20). **No secret is ever committed here.** REST authenticates with the
  `X-Finnhub-Token` header, never a query-string parameter. The trade websocket authenticates the way
  Finnhub's published handshake requires: `?token=` on the connect URL. Do not "fix" that path onto a
  header — it would break the stream. Do not put the token in a *REST* URL.
- **R-9 Free-tier aware.** A rate limit (HTTP 429) surfaces as `FinnhubRateLimitException`, with `RetryAfter`,
  on every REST endpoint rather than being swallowed, so the consumer can degrade (gh#27).
- **R-10 Errors are the caller's to handle.** Transient faults on these read-only calls are retried a bounded
  number of times (`RetryOptions`, honouring `Retry-After` up to `MaxDelay`); anything left, and every refusal,
  surfaces as `FinnhubApiException` with the status, or none when no answer arrived. The client never waits out
  a `Retry-After` longer than `MaxDelay` ([ADR-0005](adr/0005-rest-resilience-and-errors.md), gh#27).

## Relationship to the sibling clients

`MarqSpec.Client.ProjectX` (execution + market data) and `MarqSpec.Client.Tradovate` (execution) are the
execution-venue siblings; `MarqSpec.Client.Tiingo` is the other data-only news sibling. All follow the same
**convention** (typed, async, injected transport, config-sourced auth, no shared public interface) so the
consumer's adapters are parallel in shape — but each client's signatures are its own, mirroring its provider's
actual API rather than a forced abstraction.
