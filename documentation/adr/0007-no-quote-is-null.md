# ADR-0007 — A symbol Finnhub has no quote for is `null`, not an error and not a zero price

**Status:** Accepted (2026-12-08, gh#34)

## Context

Finnhub's `/quote` answers a symbol it has no quote for (unknown, delisted, or nothing to report yet) with HTTP
200 and an empty snapshot: zero prices, `d` and `dp` null, `t` 0. No Finnhub document states this. It is observed
behaviour, modelled by the fake server, and not yet confirmed against the real API: the live tier has a test for it
that has not run with a real key
(gh#36).

`GetQuoteAsync` mapped that body like any other. The caller got a `FinnhubQuote` with a price of zero, stamped
1970-01-01. A consumer that uses the quote as a cross-asset reference reads it as a real price, or has to know
to check the timestamp. The root rule says anything that reports "it did not happen" must know that; the same
holds the other way round, for a result that says "here is a price".

## Decision

**`GetQuoteAsync` returns `Task<FinnhubQuote?>`, and `null` means Finnhub has no quote for the symbol.**

- The test is the timestamp: `t <= 0` is no quote. A real snapshot always carries a time; zero prices alone are
  not the test, because a price can legitimately be near zero and `c` alone says nothing about the market.
- It is logged at Debug, not Warning. It is an answer, not a failure.
- Every other outcome is unchanged: a non-success status, a 429, no answer, or an unreadable body still throws
  the error model of [ADR-0005](0005-rest-resilience-and-errors.md). A `null` body (not an empty snapshot) is
  still a `FinnhubApiException` with 200.

## Alternatives considered

- **Throw a typed `FinnhubSymbolNotFoundException`.** Tempting, because the rest of the surface reports outcomes
  as typed exceptions. Rejected: Finnhub answered, successfully, and the answer is "nothing". An exception would
  also land inside a consumer's existing `catch (FinnhubApiException)`, the branch that means "degrade to another
  source", which is the wrong reaction to a symbol that does not exist anywhere. A nullable return makes the case
  visible at compile time instead.
- **Keep returning the zero quote and document the 1970 timestamp.** Rejected: it hands every consumer the same
  check to write, and the one that forgets it trades on a zero.
- **Treat zero prices as no quote.** Rejected as the test, for the reason above; `t` is the field that means "no
  snapshot".

## Consequences

- Breaking for every caller: `FinnhubQuote` becomes `FinnhubQuote?`, so nullable-aware code must handle `null`.
  Allowed by review decision D5; ~~the trading-copilot adapter change is W11.~~
- The rule keys on `t`, which Finnhub's official Go SDK does not model in its `Quote` type. If Finnhub ever omitted
  `t`, it would read as 0 and every quote would come back `null`. The live tier's priced-quote test catches that,
  and its no-quote test catches an unknown symbol answered another way (a 404, or an error body). Either failure is
  the signal to revisit this record; the run is tracked in
  gh#36.

## Decision log

### Update 2026-12-09

This library is developed independently, like the ProjectX client: the owner decided that trading-copilot is not
this repository's concern (gh#46). The trading-copilot items struck through in this record are not work this repository
owes; a consumer adopts the change in its own repository. The decision above stands.

### Update 2026-12-29

The live tier has now run with a real key (gh#36), on Refit 18.0.0, before the 18.2.1 bump. Both quote tests
passed: a priced symbol came back priced, and an unknown symbol came back as the empty snapshot this record
describes, so `null` is confirmed against the real API. The first run had one market-news test time out, which
passed on a rerun. The decision above stands.
