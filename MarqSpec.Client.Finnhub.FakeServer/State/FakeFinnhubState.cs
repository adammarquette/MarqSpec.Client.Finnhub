using MarqSpec.Client.Finnhub.Api.Models;

namespace MarqSpec.Client.Finnhub.FakeServer.State;

/// <summary>
/// The fake's deterministic seed and everything it recorded. Thread-safe; reset between tests.
/// </summary>
public sealed class FakeFinnhubState
{
    /// <summary>
    /// The only token the fake accepts, on the REST header and on the websocket handshake. A placeholder: no real
    /// credential exists anywhere in this tier.
    /// </summary>
    public const string AcceptedToken = "fake-finnhub-token-not-a-secret";

    private readonly Lock _lock = new();
    private readonly List<RecordedRequest> _requests = [];
    private readonly Dictionary<string, FaultDirective> _faults = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Seeded market news, by Finnhub category.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<FinnhubNewsArticle>> News { get; } =
        new Dictionary<string, IReadOnlyList<FinnhubNewsArticle>>(StringComparer.Ordinal)
        {
            ["general"] =
            [
                new("general", 1767225600, "Stocks open higher", 7001, "https://img.test/7001.png", "", "Reuters",
                    "Equities rose at the open.", "https://news.test/7001"),
                new("general", 1767222000, "Treasury yields steady", 7000, null, "SPY,TLT", "Bloomberg",
                    "Yields held near recent levels.", "https://news.test/7000"),
            ],
            ["forex"] =
            [
                new("forex", 1767218400, "Dollar edges lower", 6999, null, "", "CNBC", "The dollar slipped.",
                    "https://news.test/6999"),
            ],
            ["crypto"] =
            [
                new("crypto", 1767214800, "Bitcoin holds gains", 6998, null, "BINANCE:BTCUSDT", "CoinDesk",
                    "Bitcoin held its weekly gains.", "https://news.test/6998"),
            ],
            ["merger"] = [],
        };

    /// <summary>Seeded company news, by symbol, newest first: three days of AAPL across a month boundary.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<FinnhubNewsArticle>> CompanyNews { get; } =
        new Dictionary<string, IReadOnlyList<FinnhubNewsArticle>>(StringComparer.Ordinal)
        {
            ["AAPL"] =
            [
                // 2026-02-01 00:30 UTC
                new("company", 1769905800, "Apple supplier update", 8003, null, "AAPL", "Reuters",
                    "A supplier raised guidance.", "https://news.test/8003"),
                // 2026-01-31 23:30 UTC
                new("company", 1769902200, "Apple shares close higher", 8002, null, "AAPL", "MarketWatch",
                    "Shares rose into the close.", "https://news.test/8002"),
                // 2026-01-02 14:00 UTC
                new("company", 1767362400, "Apple starts the year flat", 8001, null, "AAPL", "Bloomberg",
                    "Little changed in early trade.", "https://news.test/8001"),
            ],
        };

    /// <summary>Seeded quotes, by symbol. An unknown symbol answers all zeros, as Finnhub does.</summary>
    public static IReadOnlyDictionary<string, QuoteSeed> Quotes { get; } =
        new Dictionary<string, QuoteSeed>(StringComparer.Ordinal)
        {
            ["AAPL"] = new(231.45m, 1.2m, 0.5212m, 232.1m, 229.8m, 230.0m, 230.25m, 1767225600),
            ["SPY"] = new(601.12m, -0.88m, -0.1462m, 603.4m, 600.05m, 602.5m, 602.0m, 1767225660),
            ["BINANCE:BTCUSDT"] = new(97123.45m, 512.3m, 0.5303m, 97500m, 96000.1m, 96611.15m, 96611.15m, 1767225720),
        };

    /// <summary>Records a REST request that reached the fake.</summary>
    public void Record(RecordedRequest request)
    {
        lock (_lock)
        {
            _requests.Add(request);
        }
    }

    /// <summary>The REST requests seen on <paramref name="path"/>, oldest first.</summary>
    public IReadOnlyList<RecordedRequest> RequestsTo(string path)
    {
        lock (_lock)
        {
            return [.. _requests.Where(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))];
        }
    }

    /// <summary>Arms a fault, replacing any earlier one on the same path.</summary>
    public void Arm(FaultDirective fault)
    {
        lock (_lock)
        {
            _faults[fault.Path] = fault;
        }
    }

    /// <summary>The fault armed on <paramref name="path"/>, if any.</summary>
    public FaultDirective? FaultFor(string path)
    {
        lock (_lock)
        {
            return _faults.GetValueOrDefault(path);
        }
    }

    /// <summary>Clears recorded requests and faults.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _requests.Clear();
            _faults.Clear();
        }
    }
}

/// <summary>One seeded quote, in Finnhub's field order.</summary>
public sealed record QuoteSeed(
    decimal Current,
    decimal Change,
    decimal PercentChange,
    decimal High,
    decimal Low,
    decimal Open,
    decimal PreviousClose,
    long Timestamp);

/// <summary>What the fake saw of one REST request.</summary>
/// <param name="Path">The request path.</param>
/// <param name="QueryString">The raw query string, including the leading <c>?</c>.</param>
/// <param name="TokenHeader">The <c>X-Finnhub-Token</c> header, or null.</param>
public sealed record RecordedRequest(string Path, string QueryString, string? TokenHeader);
