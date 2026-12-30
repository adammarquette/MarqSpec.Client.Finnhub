# MarqSpec.Client.Finnhub

A typed, async .NET client for **Finnhub's news REST API** and **equities/indices market data** (quote REST and
the trade websocket). It is **data-only**: it reads news and prices, and does not place orders, hold accounts or
execute anything.

## Install

```bash
dotnet add package MarqSpec.Client.Finnhub
```

Targets `net10.0`.

## Configure

The clients read the `Finnhub` configuration section. The API key is taken from the `FINNHUB_API_KEY`
environment variable first, then `Finnhub__ApiKey`, then the section, so it never has to live in a tracked file.

```json
{
  "Finnhub": {
    "BaseUrl": "https://finnhub.io/api/v1",
    "WebsocketUrl": "wss://ws.finnhub.io",
    "MaxSubscribedSymbols": 50,
    "WebSocketOptions": {
      "InitialReconnectDelay": "00:00:01",
      "MaxReconnectDelay": "00:00:30",
      "CloseTimeout": "00:00:05",
      "MaxMessageSize": 1048576
    }
  }
}
```

| Key | Default | Notes |
|---|---|---|
| `ApiKey` | (none) | Required. Prefer `FINNHUB_API_KEY` or user secrets. |
| `BaseUrl` | `https://finnhub.io/api/v1` | Absolute http(s) URL. |
| `WebsocketUrl` | `wss://ws.finnhub.io` | Absolute ws(s) URL. |
| `MaxSubscribedSymbols` | `50` | The free tier's cap. Finnhub ignores over-cap subscribes silently, so the client refuses them. |
| `WebSocketOptions:InitialReconnectDelay` | `00:00:01` | First wait after a drop; doubles per consecutive failure. Must be positive. |
| `WebSocketOptions:MaxReconnectDelay` | `00:00:30` | The longest wait between reconnects. At least the initial delay. |
| `WebSocketOptions:CloseTimeout` | `00:00:05` | How long a graceful close waits for the server, and how long the `MessageTooBig` close may take to send. Must be positive. |
| `WebSocketOptions:MaxMessageSize` | `1048576` | The largest message in bytes (1 MiB). A longer one is a drop: the socket closes with `MessageTooBig` and the stream reconnects. Must be positive. A stream built by hand must pass its `WebSocketOptions` to `ClientWebSocketTransport(WebSocketOptions)`, or it gets this default. |

Options are validated when the host starts. A missing key fails start-up with a message naming `FINNHUB_API_KEY`.

## Register

```csharp
using MarqSpec.Client.Finnhub;
using MarqSpec.Client.Finnhub.DependencyInjection;

builder.Services.AddFinnhubClient(builder.Configuration);
```

This registers:

| Service | Lifetime | What it is |
|---|---|---|
| `IFinnhubNewsClient` | transient (typed `HttpClient`) | `/news` market news, `/company-news` per-symbol news |
| `IFinnhubMarketDataClient` | transient (typed `HttpClient`) | `/quote` snapshot |
| `IFinnhubQuoteStream` | singleton | trade websocket, one connection per host |

The stream's reconnect backoff and close timeout run on the `TimeProvider` the host registers, if any, and on the
system clock otherwise. `AddFinnhubClient` registers none.

## Use

```csharp
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.WebSocket;

IReadOnlyList<FinnhubNewsArticle> news = await newsClient.GetMarketNewsAsync("general", ct);

// Poll for what is new: only articles after the newest id already held.
long newest = news.Count > 0 ? news.Max(a => a.Id) : 0;
IReadOnlyList<FinnhubNewsArticle> fresh = await newsClient.GetMarketNewsAsync("general", newest, ct);

// One symbol's news over an inclusive date range, sent as yyyy-MM-dd.
IReadOnlyList<FinnhubNewsArticle> apple = await newsClient.GetCompanyNewsAsync(
    "AAPL", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), ct);

// Null when Finnhub has no quote for the symbol (it answers an unknown one with an empty snapshot).
FinnhubQuote? quote = await marketData.GetQuoteAsync("SPY", ct);
decimal? change = quote?.Change;          // signed, from the previous close
decimal? percent = quote?.PercentChange;  // 0.52 means 0.52 %

stream.ConnectionStatusChanged += (_, e) =>
    logger.LogInformation("Finnhub stream {Status} ({Failures} failures) {Reason}", e.Status, e.ConsecutiveFailures, e.Reason);
stream.ErrorReceived += (_, e) => logger.LogWarning("Finnhub stream error: {Message}", e.Message);

await stream.SubscribeAsync("SPY", ct);
await foreach (FinnhubTrade trade in stream.ReadAsync(ct))
{
    // One reader at a time: the stream re-subscribes every symbol after a reconnect.
    // trade.Conditions holds Finnhub's condition codes as text, in order; empty when it sent none.
}
```

The stream reconnects on its own until `ct` is cancelled, waiting 1 s, 2 s, 4 s … up to 30 s between failed
attempts, and replays every subscription. It never gives up by itself: to stop after N failures, cancel when
`ConsecutiveFailures` reaches N. When the reader stops, or on `await stream.DisposeAsync()`, the connection
closes with a close frame. Event handlers run on the reader's loop; one that throws is logged and ignored.

## Errors

Every REST failure is a `FinnhubApiException`, so one `catch` covers them all:

- HTTP 429 on any endpoint throws `FinnhubRateLimitException` (`StatusCode` 429, `RetryAfter` when Finnhub
  sends it).
- Any other non-success status throws `FinnhubApiException` with `StatusCode` set.
- No answer at all (connection fault, timeout, open circuit) throws `FinnhubApiException` with `StatusCode`
  `null`; `InnerException` says why.
- Your own cancellation throws `OperationCanceledException`.
- A subscribe past `MaxSubscribedSymbols` throws `FinnhubSubscriptionLimitException`.
- A Finnhub error frame on the trade stream raises `ErrorReceived`; the stream keeps reading. Reasons and error
  messages never carry the API token.

## Retries

Registered through `AddFinnhubClient`, both REST clients retry transient failures before throwing: connection
faults, timeouts, HTTP 408, 429 and 5xx. Every REST call is a read, so a retry cannot do anything twice. Bad
requests and auth failures are never retried.

```json
{
  "Finnhub": {
    "RetryOptions": { "MaxRetries": 3, "InitialDelay": "00:00:01", "MaxDelay": "00:00:10", "TotalTimeout": "00:00:30" }
  }
}
```

The back-off is exponential with jitter, from `InitialDelay`, capped at `MaxDelay`. `Retry-After` is honoured,
but a 429 that asks to wait longer than `MaxDelay` is not waited out: it throws `FinnhubRateLimitException` at
once with that `RetryAfter`, so you decide whether to wait or use another source. Each attempt times out after
10 seconds and the whole call after `TotalTimeout` (30 seconds). One attempt plus `MaxDelay` must be less than
`TotalTimeout` (at most one day), so a retry at the longest wait always fits; start-up fails naming both values
otherwise. To allow a longer `MaxDelay`, set `TotalTimeout` above `MaxDelay` plus 10 seconds. A client you
construct yourself does not retry.

## Namespaces

| Namespace | Contents |
|---|---|
| `MarqSpec.Client.Finnhub` | `IFinnhubNewsClient`, `IFinnhubMarketDataClient` and their implementations |
| `MarqSpec.Client.Finnhub.Api.Models` | `FinnhubNewsArticle`, `FinnhubQuote`, `FinnhubTrade` |
| `MarqSpec.Client.Finnhub.Configuration` | `FinnhubOptions`, `RetryOptions`, `WebSocketOptions` |
| `MarqSpec.Client.Finnhub.DependencyInjection` | `AddFinnhubClient` |
| `MarqSpec.Client.Finnhub.Exceptions` | `FinnhubApiException`, `FinnhubRateLimitException`, `FinnhubSubscriptionLimitException` |
| `MarqSpec.Client.Finnhub.WebSocket` | `IFinnhubQuoteStream`, `FinnhubQuoteStream`, `IFinnhubWebSocket`, `ClientWebSocketTransport`, `FinnhubConnectionStatus`, `FinnhubConnectionStatusChangedEventArgs`, `FinnhubStreamErrorEventArgs` |

## License

MIT.
