using System.Globalization;
using MarqSpec.Client.Finnhub;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Usage: dotnet run --project MarqSpec.Client.Finnhub.Samples -- [SYMBOL] [STREAM_SECONDS]
// Reads news, a quote and a few seconds of trades for one symbol (AAPL by default) from the real Finnhub API.
// The key comes from FINNHUB_API_KEY, Finnhub__ApiKey, user secrets or a local appsettings.json; it is never printed.

string symbol = args.Length > 0 ? args[0].ToUpperInvariant() : "AAPL";
TimeSpan streamFor = TimeSpan.FromSeconds(
    args.Length > 1 && int.TryParse(args[1], CultureInfo.InvariantCulture, out int seconds) && seconds > 0 ? seconds : 15);

IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables()
    .Build();

ServiceCollection services = new();
services.AddLogging(logging => logging
    .SetMinimumLevel(LogLevel.Warning)
    .AddFilter("MarqSpec.Client.Finnhub", LogLevel.Information)
    .AddConfiguration(configuration.GetSection("Logging"))
    .AddSimpleConsole(console => console.SingleLine = true));

// The one line a host needs: binds the Finnhub section, reads the key, validates, registers the clients.
services.AddFinnhubClient(configuration);

await using ServiceProvider provider = services.BuildServiceProvider();

try
{
    // A console app has no host to run ValidateOnStart, so ask for the options once to fail fast and clearly.
    _ = provider.GetRequiredService<IOptions<FinnhubOptions>>().Value;
}
catch (OptionsValidationException ex)
{
    Console.Error.WriteLine("Finnhub is not configured:");
    foreach (string failure in ex.Failures)
    {
        Console.Error.WriteLine($"  {failure}");
    }

    Console.Error.WriteLine("Set FINNHUB_API_KEY, or run: dotnet user-secrets set Finnhub:ApiKey <key> "
        + "--project MarqSpec.Client.Finnhub.Samples");
    return 1;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    await ShowNewsAsync(provider.GetRequiredService<IFinnhubNewsClient>(), symbol, stop.Token);
    await ShowQuoteAsync(provider.GetRequiredService<IFinnhubMarketDataClient>(), symbol, stop.Token);
    await StreamTradesAsync(provider.GetRequiredService<IFinnhubQuoteStream>(), symbol, streamFor, stop.Token);
}
catch (FinnhubRateLimitException ex)
{
    Console.Error.WriteLine($"Rate limited by Finnhub; retry after {ex.RetryAfter?.ToString() ?? "an unknown wait"}.");
    return 2;
}
catch (FinnhubApiException ex)
{
    Console.Error.WriteLine($"Finnhub call failed (status {ex.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}): "
        + ex.Message);
    return 2;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.WriteLine("Stopped.");
}

return 0;

static async Task ShowNewsAsync(IFinnhubNewsClient news, string symbol, CancellationToken ct)
{
    IReadOnlyList<FinnhubNewsArticle> general = await news.GetMarketNewsAsync("general", ct);
    Console.WriteLine($"Market news: {general.Count} articles");
    foreach (FinnhubNewsArticle article in general.Take(3))
    {
        Console.WriteLine($"  {Published(article)}  {article.Headline}");
    }

    // A poller asks only for what is newer than the newest id it already holds.
    if (general.Count > 0)
    {
        long newest = general.Max(a => a.Id);
        IReadOnlyList<FinnhubNewsArticle> fresh = await news.GetMarketNewsAsync("general", newest, ct);
        Console.WriteLine($"  Newer than id {newest}: {fresh.Count}");
    }

    DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
    IReadOnlyList<FinnhubNewsArticle> company = await news.GetCompanyNewsAsync(symbol, today.AddDays(-7), today, ct);
    Console.WriteLine($"{symbol} news, last 7 days: {company.Count} articles");
    foreach (FinnhubNewsArticle article in company.Take(3))
    {
        Console.WriteLine($"  {Published(article)}  {article.Headline}");
    }
}

static async Task ShowQuoteAsync(IFinnhubMarketDataClient marketData, string symbol, CancellationToken ct)
{
    FinnhubQuote? quote = await marketData.GetQuoteAsync(symbol, ct);
    if (quote is null)
    {
        // Finnhub answers a symbol it has no quote for with an empty snapshot; the client returns null (ADR-0007).
        Console.WriteLine($"{symbol}: no quote");
        return;
    }

    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{symbol}: {quote.Current} ({quote.Change:+0.##;-0.##;0}, {quote.PercentChange:+0.##;-0.##;0} %) "
        + $"at {quote.TimestampUtc:u}, previous close {quote.PreviousClose}"));
}

static async Task StreamTradesAsync(IFinnhubQuoteStream stream, string symbol, TimeSpan duration, CancellationToken ct)
{
    stream.ConnectionStatusChanged += (_, e) => Console.WriteLine($"  [stream] {e.Status}"
        + (e.RetryDelay is { } delay ? $", next try in {delay.TotalSeconds:0.#} s" : string.Empty)
        + (e.Reason is { Length: > 0 } reason ? $" ({reason})" : string.Empty));
    stream.ErrorReceived += (_, e) => Console.WriteLine($"  [stream] Finnhub error: {e.Message}");

    await stream.SubscribeAsync(symbol, ct);
    Console.WriteLine($"Trades for {symbol}, {duration.TotalSeconds:0} s (Ctrl+C stops):");

    // Bounded for the demo: the stream reads, and reconnects across drops, until its token is cancelled.
    using CancellationTokenSource window = CancellationTokenSource.CreateLinkedTokenSource(ct);
    window.CancelAfter(duration);

    // Cancelling the token ends the enumeration quietly, and the stream sends its close frame.
    int count = 0;
    await foreach (FinnhubTrade trade in stream.ReadAsync(window.Token))
    {
        count++;
        if (count <= 10)
        {
            string conditions = trade.Conditions.Count > 0 ? $" [{string.Join(',', trade.Conditions)}]" : string.Empty;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {trade.TimestampUtc:HH:mm:ss.fff}  {trade.Price} x {trade.Volume}{conditions}"));
        }
    }

    Console.WriteLine($"  {count} trades received. Outside market hours there may be none.");
}

static string Published(FinnhubNewsArticle article) =>
    DateTimeOffset.FromUnixTimeSeconds(article.Datetime).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
