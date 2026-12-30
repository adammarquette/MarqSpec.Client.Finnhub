# ADR-0006 — The trade stream reconnects itself, with backoff, and reports what it is doing

**Status:** Accepted (2026-12-08, gh#25)

## Context

`FinnhubQuoteStream.ReadAsync` already promised to keep reading "across drops", and it held the subscription set
so a reconnect could replay it. The promise was not kept on the paths that matter:

- A socket that closed straight after connect (bad token, server reject) was reconnected at once, forever: a
  tight connect loop against Finnhub.
- A `ConnectAsync` that threw ended the enumeration. One failed reconnect killed the feed.
- The consumer could not see any of it. No status, no reason, and Finnhub's in-band error frames were dropped.

The library's rule is that it transmits and does not decide (root `AGENTS.md`): REST calls are not retried here.
A websocket feed is different in kind. There is no single request to retry or give up on; there is a connection
the consumer asked to stay open until it cancels. Keeping that connection alive is transport.

## Decision

**The stream reconnects on its own, with exponential backoff, until its reader cancels; it reports every step.**

- A drop, a failed connect, a failed re-subscribe and a failed receive are all the same event: wait, reconnect,
  re-subscribe the whole set.
- The wait starts at `FinnhubOptions.WebSocketOptions.InitialReconnectDelay` (1 s), doubles on each consecutive failure,
  and stops growing at `MaxReconnectDelay` (30 s). It resets once a connection delivers a trade or a ping, because
  those prove the connection (and the token) work. An error frame does not reset it: a rejected token arrives as an
  error frame and then a close, and must keep backing off.
- There is **no attempt limit**. `ConnectionStatusChanged` reports Connecting, Connected, Reconnecting (with
  `ConsecutiveFailures`, `RetryDelay` and a reason) and Disconnected. A consumer that wants to give up after N
  failures, or alert, does so from that event. That keeps the decision with the consumer.
- Finnhub's `{"type":"error"}` frames raise `ErrorReceived` and log a warning. The stream keeps reading.
- Every reason and error message has the API token redacted before it reaches a log line or an event, because
  the connect URI carries it (R-8).
- When the reader stops, or the stream is disposed with `DisposeAsync`, the socket gets a normal close frame,
  bounded by `CloseTimeout` (5 s). Disposing the stream (`Dispose` or `DisposeAsync`) also wakes a reader that is
  waiting out a backoff, connecting or receiving, and ends its read.

## Alternatives considered

**A maximum attempt count, after which `ReadAsync` throws.** The obvious knob, and ProjectX's hub has one. Rejected
here because it puts a policy number in the library: the right limit depends on whether the consumer is a
long-running host (never give up) or a script (give up fast), and only the consumer knows which. The status
event gives the consumer the same power without a library default to argue with.

**Throw on connect failure and let the consumer re-call `ReadAsync`.** That is what the code did by accident.
Rejected: every consumer would have to write the same retry loop, and the subscription set already lives here.

**Jittered backoff.** Rejected for now. A host holds one connection (the stream is a singleton, ADR-0003), so
there is no herd of clients from one process to spread out, and deterministic delays are easier to test and to
read in logs. Add jitter if a deployment ever runs many hosts against one key.

**Reconnect immediately after a healthy connection drops, back off only on repeated failures.** Slightly faster
recovery from a one-off drop. Rejected: a server that accepts and then closes every connection would still be hit
in a tight loop, which is the defect being fixed. One second is a small price.

## Consequences

- `IFinnhubQuoteStream` gains `ConnectionStatus`, `ConnectionStatusChanged`, `ErrorReceived` and
  `IAsyncDisposable`; `IFinnhubWebSocket` gains `CloseAsync`. Both are breaking for implementers (D5: nothing is
  released yet).
- A misconfigured token no longer hammers Finnhub, but it also no longer fails loudly: the stream retries at 30 s
  intervals and says why in `Reason`. Consumers should watch the event.
- The stream's handlers run on the reader's loop. A handler that throws is logged and ignored, so it cannot end
  the feed.

## Decision log

### Update 2026-12-09

This library is developed independently, like the ProjectX client: the owner decided that trading-copilot is not
this repository's concern (gh#46). The trading-copilot items struck through in this record are not work this repository
owes; a consumer adopts the change in its own repository. The decision above stands.

### Update 2026-12-29

A message now has a size cap, `WebSocketOptions.MaxMessageSize`
(gh#33). Without one, a server or proxy that
never ends a message grew the transport's buffer without limit. Past the cap the message is a failed receive, so
it takes the same backoff and reconnect as any other. The `MessageTooBig` close frame is sent within `CloseTimeout`,
so a peer that has stopped reading cannot stall the reconnect. The decision above stands.

## Follow-ups

- ~~trading-copilot: subscribe to `ConnectionStatusChanged` and `ErrorReceived` when it moves to `AddFinnhubClient`.~~
