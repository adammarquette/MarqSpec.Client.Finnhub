using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.Live;

/// <summary>
/// The confirmation tier: the same public calls as the fake tier, against the real Finnhub (gh#26). Opt-in; runs
/// only when a key is present, and CI never has one. Assertions are about shape, not values, since live data moves.
/// </summary>
/// <remarks>
/// Kept in its own collection so its few calls run one at a time and stay inside the free tier's rate limit.
/// </remarks>
[Collection(Name)]
[Trait("Category", "Live")]
public sealed class LiveFinnhubTests
{
    /// <summary>The collection name.</summary>
    public const string Name = "live-finnhub";

    // R-1, R-8
    [LiveFinnhubFact]
    public async Task GetMarketNewsAsync_ShouldReturnGeneralNews_FromTheRealApi()
    {
        await using ServiceProvider provider = BuildLiveClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", CancellationToken.None);

        articles.Should().NotBeEmpty();
        articles.Should().OnlyContain(a => !string.IsNullOrWhiteSpace(a.Headline) && a.Datetime > 1_600_000_000);
    }

    // R-3, R-8
    [LiveFinnhubFact]
    public async Task GetQuoteAsync_ShouldReturnAPricedQuote_FromTheRealApi()
    {
        await using ServiceProvider provider = BuildLiveClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("AAPL", CancellationToken.None);

        quote.Should().NotBeNull();
        quote!.Symbol.Should().Be("AAPL");
        quote.Current.Should().BePositive();
        quote.TimestampUtc.Should().BeAfter(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    // gh#34, gh#36: confirms the one behaviour no Finnhub document states, which the fake tier models: a symbol
    // Finnhub has no quote for answers HTTP 200 with t = 0, and the client reports that as no quote.
    [LiveFinnhubFact]
    public async Task GetQuoteAsync_ShouldReturnNoQuote_ForASymbolFinnhubDoesNotKnow()
    {
        await using ServiceProvider provider = BuildLiveClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("ZZZZNOTASYMBOL", CancellationToken.None);

        quote.Should().BeNull();
    }

    // R-2, R-8. A week ending a few days back, so the range is settled whatever the time zone.
    [LiveFinnhubFact]
    public async Task GetCompanyNewsAsync_ShouldReturnCompanyNews_FromTheRealApi()
    {
        await using ServiceProvider provider = BuildLiveClient();
        DateOnly to = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", to.AddDays(-7), to, CancellationToken.None);

        articles.Should().NotBeEmpty();
        articles.Should().OnlyContain(a => !string.IsNullOrWhiteSpace(a.Headline) && a.Datetime > 1_600_000_000);
    }

    // R-4, R-8. A crypto pair trades around the clock, so this does not depend on market hours.
    [LiveFinnhubFact]
    public async Task ReadAsync_ShouldDeliverATrade_FromTheRealStream()
    {
        await using ServiceProvider provider = BuildLiveClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("BINANCE:BTCUSDT", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        FinnhubTrade trade = await tap.NextAsync(TimeSpan.FromSeconds(60));

        trade.Symbol.Should().Be("BINANCE:BTCUSDT");
        trade.Price.Should().BePositive();
    }

    private static ServiceProvider BuildLiveClient()
    {
        // Configuration is only the section shape here; the key is pinned from the value read before any test
        // ran, so a fake-tier test that sets FINNHUB_API_KEY in this process cannot change what is sent.
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddFinnhubClient(configuration);
        services.PostConfigure<FinnhubOptions>(options => options.ApiKey = LiveFinnhubCredentials.ApiKey ?? string.Empty);
        return services.BuildServiceProvider();
    }
}
