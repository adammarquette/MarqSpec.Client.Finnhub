# Architecture — MarqSpec.Client.Finnhub

How the library is put together, and why. Requirements are in the [PRD](prd.md) (`R-#`); decisions and their
alternatives are in [`adr/`](adr/README.md).

## The one-paragraph version

A host calls `services.AddFinnhubClient(configuration)`, which binds `FinnhubOptions` from the `Finnhub` section
(API key from `FINNHUB_API_KEY` first), validates it on start, and registers `IFinnhubNewsClient` /
`IFinnhubMarketDataClient` as typed `HttpClient` clients and `IFinnhubQuoteStream` as a singleton. Every
constructor takes `IOptions<FinnhubOptions>` and `ILogger<T>`, so a consumer can still build them by hand. Auth
is the `X-Finnhub-Token` header. Endpoints are a Refit interface; transient failures are retried behind the
standard resilience handler, and whatever is left surfaces as `FinnhubApiException`. The layout follows
`MarqSpec.Client.ProjectX` (gh#20).

## Composition

```
MarqSpec.Client.Finnhub
├── (root)                 IFinnhubNewsClient / FinnhubNewsClient           news REST
│                          IFinnhubMarketDataClient / FinnhubMarketDataClient  quote REST
├── Api/Models             FinnhubNewsArticle, FinnhubQuote, FinnhubTrade
├── Api/Rest               internal: IFinnhubRestApi (Refit), FinnhubJsonContext, FinnhubRest (error mapping)
├── Configuration          FinnhubOptions (SectionName "Finnhub", Validate), RetryOptions + the options validator,
│                          WebSocketOptions (reconnect backoff, close timeout, message cap)
├── DependencyInjection    AddFinnhubClient(IConfiguration); internal FinnhubResilience (retry pipeline)
├── Exceptions             FinnhubApiException ← FinnhubRateLimitException; FinnhubSubscriptionLimitException
└── WebSocket              IFinnhubQuoteStream / FinnhubQuoteStream over IFinnhubWebSocket
                           (ClientWebSocketTransport is the default); connection-status and
                           error-frame events
```

**Registration is a convenience, not policy.** `AddFinnhubClient` picks transport lifetimes: typed
`HttpClient` clients (transient, handlers from `IHttpClientFactory`) and one quote stream per host (singleton,
read by one consumer). It also puts the standard resilience handler in front of both REST clients, which
retries transient failures of these read-only calls. Limits and orchestration stay with the consumer, and so
does the choice to wait out a long rate limit. A consumer that wants other lifetimes constructs the types
itself. Why it looks like this: [ADR-0003](adr/0003-di-registration.md),
[ADR-0005](adr/0005-rest-resilience-and-errors.md).

## The request path

Both REST calls go through the internal Refit interface `IFinnhubRestApi` over the typed `HttpClient`
([ADR-0004](adr/0004-refit-rest-transport.md)). The token is a header parameter on every method. Each method
returns `IApiResponse<T>`, and `FinnhubRest` maps it to a result or the error model. Bodies are read through the
source-generated `FinnhubJsonContext`.

**News (R-1).** `GetMarketNewsAsync` sends `GET {BaseUrl}/news?category=…` and returns `FinnhubNewsArticle[]`
(empty when Finnhub answers `null`). The overload with `minId` adds `&minId=…`, so a poller asks only for articles
after the newest id it holds; without it, nothing extra goes on the URL (gh#34).

**Company news (R-2).** `GetCompanyNewsAsync` sends `GET {BaseUrl}/company-news?symbol=…&from=…&to=…` with the
dates written `yyyy-MM-dd` in the invariant culture, so a caller's calendar never reaches the URL. A blank symbol
or a range that ends before it starts is refused before any request. Same body handling as market news
(gh#34).

**Quote (R-3).** `GetQuoteAsync` sends `GET {BaseUrl}/quote?symbol=…` and maps the single-letter payload to
`FinnhubQuote`, change (`d`) and percent change (`dp`) included; both are nullable because Finnhub sends them as
null. Finnhub answers a symbol it has no quote for with HTTP 200, zero prices and `t: 0`. That is returned as
`null`, never as a zero price stamped 1970 ([ADR-0007](adr/0007-no-quote-is-null.md)). The shape is observed,
not documented, so the fake models it and the live tier checks it; the live run on 2026-12-29 confirmed it
(gh#36, gh#34).

**Trades (R-4).** `FinnhubQuoteStream` subscribes through `IFinnhubWebSocket`. Crossing Finnhub's free-tier
subscription cap surfaces `FinnhubSubscriptionLimitException`. The default transport is
`ClientWebSocketTransport`, which gathers a message's bytes across receive chunks and decodes once, so a UTF-8
character split across chunks survives, and stops at `WebSocketOptions.MaxMessageSize`: a longer message closes the
socket with `MessageTooBig` and counts as a failed receive
(gh#33); tests substitute a stub. A drop, failed connect, failed re-subscribe or
failed receive leads to one place: wait out an exponential backoff (`FinnhubOptions.WebSocketOptions`), reconnect,
re-subscribe the set. `ConnectionStatusChanged` and `ErrorReceived` report it, token redacted. One gate guards
the socket swap and every send. When the reader stops, the socket gets a close frame. Why:
[ADR-0006](adr/0006-websocket-reconnect-policy.md). Each trade carries Finnhub's condition codes (`c`) as text,
in order; a code sent as a number is kept as its text and anything else is skipped, so a malformed code never
costs the print (gh#34).

REST never puts the token in a URL (R-8). The trade websocket does: Finnhub's published handshake is
`{WebsocketUrl}?token=…` on connect. That split is load-bearing — a later change that "makes auth
consistent" by moving the WS token into a header will silently stop ticks.

## Failure semantics

- **Transient REST failures are retried** when registered through `AddFinnhubClient`
  ([ADR-0005](adr/0005-rest-resilience-and-errors.md)): transport faults, timed-out attempts, 408, 429 and 5xx,
  up to `RetryOptions.MaxRetries` with exponential back-off capped at `MaxDelay`, honouring `Retry-After` (delta
  or date). Safe because every REST call is a `GET`. A `Retry-After` longer than `MaxDelay` is not waited out: it
  surfaces so the consumer decides. Refusals (400, 401, 403, 404) are never retried.
- **What is left surfaces as `FinnhubApiException`.** `StatusCode` is the HTTP status when Finnhub answered and
  `null` when no answer arrived (`InnerException` says why). HTTP 429 is `FinnhubRateLimitException` (a
  `FinnhubApiException` with 429 and `RetryAfter`) on every endpoint alike. A 200 with an unusable body is a
  `FinnhubApiException` with 200. A 200 quote with no timestamp is not a failure: it is no quote, returned as
  `null`. The caller's own cancellation is `OperationCanceledException`.
- **The trade stream reconnects itself** until its reader cancels or the stream is disposed, with exponential
  backoff and no attempt limit ([ADR-0006](adr/0006-websocket-reconnect-policy.md)). Finnhub error frames and
  each connection transition are raised as events; the consumer decides when to give up.
- A missing API token fails at host start (`OptionsValidationException`, via `ValidateOnStart`) and, for a
  hand-built client, at construction (`InvalidOperationException`), never on the first call. The message names
  `FINNHUB_API_KEY`.

## The consumer boundary

| This library provides | The consumer provides |
|---|---|
| Transport, serialization, header auth, `AddFinnhubClient` | Policy, limits, orchestration |
| Typed models and errors | `NewsItem` / context-market-data domain types |
| Raw Finnhub payloads | Dedup, relevance, storage |

## Testing shape

| Tier | Project | Backing | Runs |
|---|---|---|---|
| Unit | `MarqSpec.Client.Finnhub.Tests` | stubbed `HttpMessageHandler` / websocket, no I/O | always, in seconds |
| Integration | `MarqSpec.Client.Finnhub.IntegrationTests` | `MarqSpec.Client.Finnhub.FakeServer` on an ephemeral Kestrel port (REST + trade websocket), plus one loopback `HttpListener` test; no credentials | always |
| Live | same project, `Category=Live`, `[LiveFinnhubFact]` | the real Finnhub API | opt-in: runs only when a key is set (`FINNHUB_API_KEY`, `Finnhub__ApiKey` or user secrets) |

The fake server is the clients' counterpart, not a mock: the tests resolve the clients from `AddFinnhubClient`,
drive the fake through its `/_control` surface, and assert what it **recorded** (the token header, the query
string, the websocket handshake and subscriptions). Clients built for it are pinned to it after
`AddFinnhubClient`, so a key in the developer's environment is never sent. The fake can drift from the real
Finnhub; the live tier is what catches that (gh#26).

## Samples

`MarqSpec.Client.Finnhub.Samples` is a console app, not packed, that registers the clients with
`AddFinnhubClient` and calls each one against the real API: market news and a `minId` follow-up, company news,
a quote (printing `no quote` for `null`), and a bounded read of the trade stream. It reads the key the way a host
does and never prints it (R-8). Its `appsettings.example.json` shows every option at its default with an empty
key; a unit test binds it to `FinnhubOptions` with unknown keys refused, so the template cannot drift from the
options (gh#37). Pointed at the fake
server's URLs it runs offline.

## Known shape issues

- The trade websocket authenticates with `?token=` on the connect URL. REST does not. See R-8.
- The library is `net10.0` only. Multi-targeting would be a new ADR, not an assumption of the template.
