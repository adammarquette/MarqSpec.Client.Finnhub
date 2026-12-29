# MarqSpec.Client.Finnhub

A typed, async .NET client for **Finnhub's news REST API** and **equities/indices market-data** (quote REST +
trade websocket). It is **data-only**: it discovers news and prices, and does **not** place orders, hold
accounts, or execute anything.

> **Status:** news REST (`GetMarketNewsAsync`, `GetCompanyNewsAsync`) and the market-data surface (quote REST +
> trade websocket) have shipped.

## What this is

A sibling of [`MarqSpec.Client.ProjectX`](https://github.com/adammarquette/MarqSpec.Client.ProjectX) and
`MarqSpec.Client.Tradovate` — parallel in shape
and convention, deliberately **different in signatures**. The clients must **not** share a public interface; the
venue-neutral symmetry belongs in the application that consumes them, not here.

**Tracking issues:** news scaffold
`trading-copilot#383`, news flow
`adammarquette/trading-copilot#439`, market-data surface
`adammarquette/trading-copilot#495`. Repo standards backfill:
`adammarquette/trading-copilot#1168` (of
`adammarquette/trading-copilot#701`).

## Consumers

This is independent software, like the ProjectX client: any .NET 10 application can take the package, and
nothing here depends on a particular consumer.

## Layout

```
MarqSpec.Client.Finnhub/
  MarqSpec.Client.Finnhub/                 # the client library (net10.0), ProjectX-shaped
    FinnhubNewsClient.cs                   # news REST — GetMarketNewsAsync, GetCompanyNewsAsync
    FinnhubMarketDataClient.cs             # quote REST — GetQuoteAsync
    Api/Models/                            # FinnhubNewsArticle, FinnhubQuote, FinnhubTrade
    Api/Rest/                              # internal Refit interface + JSON context
    Configuration/                         # FinnhubOptions — key from FINNHUB_API_KEY, never in source
    DependencyInjection/                   # AddFinnhubClient(IConfiguration)
    Exceptions/                            # FinnhubApiException, rate-limit and subscription-limit errors
    WebSocket/                             # FinnhubQuoteStream over IFinnhubWebSocket
    README.md                              # the package README (consumer guide)
  MarqSpec.Client.Finnhub.Tests/           # stubbed transport, no key/network
  MarqSpec.Client.Finnhub.FakeServer/      # in-process fake Finnhub (REST + trade websocket) for the tests
  MarqSpec.Client.Finnhub.IntegrationTests/  # against the fake server, no credentials; opt-in Live tier
  MarqSpec.Client.Finnhub.Samples/         # console app: every call, wired with AddFinnhubClient
  MarqSpec.Client.Finnhub.slnx
  documentation/                           # PRD, architecture, ADRs, agent contracts
  CONTRIBUTING.md · AGENTS.md · LICENSE
```

## Use

```csharp
using MarqSpec.Client.Finnhub;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.DependencyInjection;

// Binds the Finnhub section, reads the key from FINNHUB_API_KEY (never a tracked file), validates on start.
builder.Services.AddFinnhubClient(builder.Configuration);

// Then inject IFinnhubNewsClient, IFinnhubMarketDataClient or IFinnhubQuoteStream.
// marketData: an injected IFinnhubMarketDataClient; ct: the caller's CancellationToken.
FinnhubQuote? quote = await marketData.GetQuoteAsync("SPY", ct);   // null when Finnhub has no quote
```

Every option, the error model and the retries: the [package README](MarqSpec.Client.Finnhub/README.md). A
runnable walk through every call, with an `appsettings.example.json`:
[`MarqSpec.Client.Finnhub.Samples`](MarqSpec.Client.Finnhub.Samples/README.md).

## Build

```bash
dotnet build MarqSpec.Client.Finnhub.slnx
dotnet format MarqSpec.Client.Finnhub.slnx --verify-no-changes
dotnet test MarqSpec.Client.Finnhub.slnx --filter "Category!=Live"
dotnet run --project MarqSpec.Client.Finnhub.Samples   # needs FINNHUB_API_KEY
```

How we work: [`CONTRIBUTING.md`](CONTRIBUTING.md). Agent contracts: [`AGENTS.md`](AGENTS.md). Route docs from
[`documentation/README.md`](documentation/README.md).

## Why a separate repo

Vendored client code lives outside the consumer's `Directory.Build.props`, so a third-party client is not forced
to satisfy the app's house rules, and its release cadence is its own. This is the established venue-client
pattern (ProjectX, Tradovate, Webull).

## License

MIT — see [`LICENSE`](LICENSE).

## Where to find things

| Path | What's there |
|---|---|
| [`documentation/`](documentation/) | PRD, architecture, engineering standards, CI setup, ADRs, routed from [`documentation/README.md`](documentation/README.md) |
| [`documentation/agents/`](documentation/agents/) | Every agent role contract, indexed by [`agents/README.md`](documentation/agents/README.md) |
| `AGENTS.md` · `CLAUDE.md` | Orientation for AI coding agents; each `CLAUDE.md` is a shim that imports the `AGENTS.md` beside it |
| `.github/` | CI workflows ([`ci-setup.md`](documentation/ci-setup.md)) |
| `scripts/` | The claim, PR-hygiene, docs and review helpers, with their tests in `scripts/tests/` |

