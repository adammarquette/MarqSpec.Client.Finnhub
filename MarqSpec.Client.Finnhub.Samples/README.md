# MarqSpec.Client.Finnhub.Samples

A console app that wires the client the way a host does, with `AddFinnhubClient`, and exercises each call
against the real Finnhub API: market news (and a `minId` follow-up), one symbol's news for the last seven days,
its quote, then a few seconds of its trades from the websocket. It is not part of the package.

## Set the key

The key is read from `FINNHUB_API_KEY` first, then `Finnhub__ApiKey`, user secrets, or a local
`appsettings.json`. It is never printed or logged. A free Finnhub key is enough.

```bash
# Environment variable
export FINNHUB_API_KEY="your-key"          # PowerShell: $env:FINNHUB_API_KEY = "your-key"

# Or user secrets, kept outside the repository
dotnet user-secrets set Finnhub:ApiKey "your-key" --project MarqSpec.Client.Finnhub.Samples
```

To change other settings, copy [`appsettings.example.json`](appsettings.example.json) to `appsettings.json` in
this folder. That file is git-ignored; keep the key out of it anyway. The example shows every option at its
default, and a unit test keeps it in step with `FinnhubOptions`.

## Run it

```bash
dotnet run --project MarqSpec.Client.Finnhub.Samples                # AAPL, 15 seconds of trades
dotnet run --project MarqSpec.Client.Finnhub.Samples -- MSFT 30     # another symbol, 30 seconds
```

Ctrl+C stops it. With no key it says which settings it looked for and exits with code 1. A Finnhub error or a
rate limit prints the status and exits with code 2.

Outside US market hours the trade stream connects and subscribes but may deliver nothing. An unknown symbol
shows `no quote`, because Finnhub answers it with an empty snapshot and the client returns `null`
([ADR-0007](../documentation/adr/0007-no-quote-is-null.md)).

## Without a key

The fake Finnhub server used by the integration tests runs on its own, so the sample can run offline:

```bash
dotnet run --project MarqSpec.Client.Finnhub.FakeServer -- --urls http://127.0.0.1:5080

FINNHUB_API_KEY=fake-finnhub-token-not-a-secret \
Finnhub__BaseUrl=http://127.0.0.1:5080/api/v1 \
Finnhub__WebsocketUrl=ws://127.0.0.1:5080/ \
dotnet run --project MarqSpec.Client.Finnhub.Samples
```

Trades arrive only when you push them through the fake's `/_control/socket/trades` endpoint.

## Where to read next

- [`Program.cs`](Program.cs): the whole sample, one method per call.
- The [package README](../MarqSpec.Client.Finnhub/README.md): every option, the error model and the retries.
