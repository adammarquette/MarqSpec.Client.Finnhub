# ADR-0005 — Transient REST failures are retried; what is left surfaces as FinnhubApiException

**Status:** Accepted (2026-12-08, gh#27). Supersedes the "no retry" clause of
[ADR-0003](0003-di-registration.md).

## Context

The library has said "nothing is retried here" since it was extracted: ADR-0003 registered the REST clients
with "no retry, limit or schedule", R-10 said the client "does not retry silently", and the coding contract said
"it does not retry". Every consumer therefore wrapped every call in its own retry, and a single dropped
connection or a Finnhub 502 reached trading-copilot as a failed news poll.

Errors were also inconsistent. A quote 429 was `FinnhubRateLimitException`; a news 429 was
`HttpRequestException` (defect 1); other failures were `HttpRequestException` from `EnsureSuccessStatusCode`, with
the status only in its `StatusCode` property and transport faults indistinguishable from refusals.

MarqSpec.Client.ProjectX puts `AddStandardResilienceHandler` in front of its typed clients, tuned from a
`RetryOptions` section and honouring `Retry-After`, and throws `ProjectXApiException` carrying the status. Adam
chose to follow it (decision D7: "Refit + resilience"; D5: breaking changes are acceptable).

The root contract asks two things of anything that resends: prove the operation tolerates a replay, and never
report "it did not happen" without knowing it.

## Decision

**Both typed REST clients sit behind the standard resilience handler, and every REST failure the caller sees is
a `FinnhubApiException`.**

Retry (`FinnhubOptions.RetryOptions`, bound from `Finnhub:RetryOptions`):

- Retried: a transport fault (`HttpRequestException`), a timed-out attempt, HTTP 408, 429 and 5xx.
- Never retried: 400, 401, 403, 404 and any other refusal. They fail the same way every time.
- `MaxRetries` 3 (1 to 10), exponential back-off with jitter from `InitialDelay` 1 s, capped at `MaxDelay` 10 s.
- `Retry-After` is honoured in both forms (delta and HTTP date). A 429 or 5xx whose `Retry-After` asks for
  longer than `MaxDelay` is **not** retried: it surfaces at once, so the consumer decides whether to wait a
  minute. Waiting that long inside a library call would be a policy decision.
- The rest of the standard handler stays at its defaults: 10 s per attempt, 30 s in total, a circuit breaker and
  a concurrency limiter. `MaxDelay` defaults to 10 s so at least one retry fits in the 30 s total.

Why a replay is safe: every REST call this library makes is a `GET` of public market data (R-5). Resending one
cannot do anything twice. A write endpoint added later must not inherit this pipeline without its own ADR.

Errors, after the pipeline gives up:

- `FinnhubApiException` (new, non-sealed) with `int? StatusCode`. A status means Finnhub answered; `null` means no
  answer arrived (transport fault, timeout, open circuit) and `InnerException` says which.
- `FinnhubRateLimitException` now derives from it, with `StatusCode` 429 and `RetryAfter`, on **both** news and
  quotes.
- A 200 whose body is unusable (a `null` quote, unreadable JSON) is `FinnhubApiException` with status 200.
- The caller's own cancellation stays `OperationCanceledException`.
- No message contains the token.

The pipeline is added in `AddFinnhubClient`. A hand-built client gets the error model but not the retries, which
are the host's to add.

## Alternatives considered

**Keep "no retry" and let each consumer wrap calls.** The previous decision, and it keeps the library free of any
behaviour a consumer cannot see. Rejected because every consumer was writing the same retry for the same
transient faults, on read-only calls where resending is provably harmless, and because ProjectX already made the
opposite choice. What stays with the consumer is the decision that is genuinely policy: whether to wait out a
long rate limit or degrade to another source.

**Honour every `Retry-After`, however long.** Tempting because it is "correct HTTP". Rejected: a 60 s wait inside
`GetQuoteAsync` blocks the caller past any sane timeout and hides the rate limit from the one party that can act
on it.

**Polly's built-in `ShouldRetryAfterHeader`.** Rejected: it reads only what it reads and cannot refuse an
over-long wait. A small delay generator reads both header forms and pairs with `ShouldRetry`.

**Keep `HttpRequestException` as the error type.** It is what consumers already catch. Rejected because it cannot
tell "Finnhub refused" from "no answer", and the rate limit would stay a special case only on one endpoint.

**A sealed `FinnhubApiException`.** Rejected: the rate limit has to be one, so a single catch covers every REST
failure.

## Consequences

- **Breaking:** news no longer throws `HttpRequestException`; quotes no longer throw it for 4xx/5xx. Both throw
  `FinnhubApiException` or `FinnhubRateLimitException`. ~~trading-copilot's catch blocks need updating.~~
- A transient failure now costs up to `MaxRetries` resends and up to 30 s before it surfaces. A consumer that
  wants fail-fast sets `MaxRetries` to 1 or builds the clients by hand.
- New dependency: `Microsoft.Extensions.Http.Resilience` (Polly v8) flows to consumers. It is a .NET Platform
  Extensions package, where Microsoft supports only the latest release, so it tracks that release (11.1.0 as of
  2026-12-29). In its `net10.0` build its runtime dependencies are all 10.0.x, so it leaves consumers on the
  10.0.x line with the rest of `Microsoft.Extensions.*` here, which stays on 10.0.x while the target is
  `net10.0` (gh#66).
- R-9 and R-10 change: rate limits are typed on every endpoint, and transient faults are retried before they
  surface.

## Decision log

### Update 2026-12-09

This library is developed independently, like the ProjectX client: the owner decided that trading-copilot is not
this repository's concern (gh#46). The trading-copilot items struck through in this record are not work this repository
owes; a consumer adopts the change in its own repository. The decision above stands.

### Update 2026-12-29

`MaxDelay` is now checked against the total timeout
(gh#31). A large `MaxDelay` used to fit the
options' own checks while the pipeline's fixed 30-second total cut its retries short without a word.

- **Chosen:** the total is exposed as `RetryOptions.TotalTimeout` (default 30 s, the pipeline's default), and
  start-up fails unless one attempt (the fixed 10 s attempt timeout) plus `MaxDelay` is less than it, naming both
  values. That is the invariant the defaults were already chosen to keep: at least one retry at the longest wait
  fits. A host that wants a longer `MaxDelay` raises `TotalTimeout` with it.
- **The cost:** the chosen rule assumes the failing attempt took its full 10 s. A 429 or 5xx usually answers in
  milliseconds, so a `MaxDelay` from 20 to 29 s with the default total worked in 0.1.0 in the common case, and is
  now refused at start. That is a breaking change, accepted before 1.0 because the failure is loud, names both
  values and takes one setting to fix. A rule that never refuses a working setup would instead refuse, at run
  time, a `Retry-After` that cannot fit the time left, surfacing `FinnhubRateLimitException` as a wait over
  `MaxDelay` already does; that is a possible follow-up.
- **Not chosen:** checking `MaxRetries × MaxDelay` too. Only a run of `Retry-After` waits near `MaxDelay`
  reaches that sum; the jittered back-off normally stays far below it. It would refuse many more working
  configurations than the chosen rule does, among them `MaxRetries` 5 with the defaults. Such a run is cut by the
  total timeout and surfaces as a timeout, which `FinnhubApiException` already reports.
- **Not exposed:** the attempt timeout. The standard handler requires the circuit breaker's sampling window to
  be at least twice it, so changing it alone could fail the pipeline's own validation.

The rest of the decision above stands.

## Follow-ups

- ~~trading-copilot: catch `FinnhubApiException` / `FinnhubRateLimitException` instead of `HttpRequestException`.~~
- The websocket's reconnect policy is separate (W6) and is not governed by this record.
