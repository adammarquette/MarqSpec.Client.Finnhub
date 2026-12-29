using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.FakeServer;

/// <summary>
/// <c>GetQuoteAsync</c>, resolved from <c>AddFinnhubClient</c>, against the fake Finnhub server (gh#26).
/// </summary>
[Collection(FakeFinnhubCollection.Name)]
[Trait("Category", "Integration")]
public sealed class QuoteThroughFakeServerTests(FakeFinnhubFixture fake) : IAsyncLifetime
{
    private const string QuotePath = "/api/v1/quote";

    public Task InitializeAsync() => fake.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // R-3, R-6, gh#34: every field lands where it belongs, d and dp included, and the epoch is seconds.
    [Fact]
    public async Task GetQuoteAsync_ShouldMapEveryField_FromFinnhubsWireShape()
    {
        await using ServiceProvider provider = fake.BuildClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("AAPL", CancellationToken.None);

        QuoteSeed seed = FakeFinnhubState.Quotes["AAPL"];
        quote.Should().Be(new FinnhubQuote(
            "AAPL",
            seed.Current,
            seed.Change,
            seed.PercentChange,
            seed.High,
            seed.Low,
            seed.Open,
            seed.PreviousClose,
            DateTimeOffset.FromUnixTimeSeconds(seed.Timestamp)));
    }

    // gh#34: a falling market's change is negative, not lost to a sign or an absolute value.
    [Fact]
    public async Task GetQuoteAsync_ShouldKeepTheSignOfTheChange_WhenTheMarketIsDown()
    {
        await using ServiceProvider provider = fake.BuildClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("SPY", CancellationToken.None);

        quote!.Change.Should().Be(-0.88m);
        quote.PercentChange.Should().Be(-0.1462m);
    }

    // gh#34: Finnhub answers a symbol it has no quote for with HTTP 200, zero prices and t = 0. That is no quote,
    // never a zero price stamped 1970.
    [Fact]
    public async Task GetQuoteAsync_ShouldReturnNoQuote_WhenFinnhubHasNoneForTheSymbol()
    {
        await using ServiceProvider provider = fake.BuildClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("NOT-A-SYMBOL", CancellationToken.None);

        quote.Should().BeNull();
        (await fake.RequestsToAsync(QuotePath)).Should().ContainSingle()
            .Which.QueryString.Should().Be("?symbol=NOT-A-SYMBOL");
    }

    // R-8: header, never a query-string parameter.
    [Fact]
    public async Task GetQuoteAsync_ShouldSendTheTokenAsAHeader_AndNeverInTheUrl()
    {
        await using ServiceProvider provider = fake.BuildClient();

        await provider.GetRequiredService<IFinnhubMarketDataClient>().GetQuoteAsync("SPY", CancellationToken.None);

        RecordedRequest seen = (await fake.RequestsToAsync(QuotePath)).Should().ContainSingle().Subject;
        seen.TokenHeader.Should().Be(FakeFinnhubFixture.Token);
        seen.QueryString.Should().Be("?symbol=SPY").And.NotContain(FakeFinnhubFixture.Token);
    }

    // A crypto symbol carries a colon: it must arrive as the symbol, not as a broken URL.
    [Fact]
    public async Task GetQuoteAsync_ShouldEscapeTheSymbol_SoAnExchangePrefixedSymbolArrivesIntact()
    {
        await using ServiceProvider provider = fake.BuildClient();

        FinnhubQuote? quote = await provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("BINANCE:BTCUSDT", CancellationToken.None);

        quote!.Symbol.Should().Be("BINANCE:BTCUSDT");
        quote.Current.Should().Be(97123.45m);
        (await fake.RequestsToAsync(QuotePath)).Should().ContainSingle()
            .Which.QueryString.Should().Be("?symbol=BINANCE%3ABTCUSDT");
    }

    // R-9: a rate limit is its own outcome, carrying when to come back.
    [Fact]
    public async Task GetQuoteAsync_ShouldThrowRateLimitWithRetryAfter_WhenFinnhubReturns429()
    {
        await fake.ArmFaultAsync(new FaultDirective(QuotePath, Status: 429, RetryAfterSeconds: 1, Body: """{"error":"API limit reached."}"""));
        await using ServiceProvider provider = fake.BuildClient();

        Func<Task> act = () => provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("AAPL", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
    }

    // R-9, R-10: a server failure surfaces with its status, and is not mistaken for a rate limit the caller would
    // wait out.
    [Fact]
    public async Task GetQuoteAsync_ShouldThrowApiExceptionNotARateLimit_WhenFinnhubFails()
    {
        await fake.ArmFaultAsync(new FaultDirective(QuotePath, Status: 500));
        await using ServiceProvider provider = fake.BuildClient();

        Func<Task> act = () => provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("AAPL", CancellationToken.None);

        FinnhubApiException thrown = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        thrown.Should().NotBeOfType<FinnhubRateLimitException>();
        thrown.StatusCode.Should().Be(500);
    }

    // R-10
    [Fact]
    public async Task GetQuoteAsync_ShouldThrowApiException_WithTheStatus_WhenFinnhubRejectsTheKey()
    {
        await using ServiceProvider provider = fake.BuildClient(s => s["Finnhub:ApiKey"] = "wrong-placeholder-token");

        Func<Task> act = () => provider.GetRequiredService<IFinnhubMarketDataClient>()
            .GetQuoteAsync("AAPL", CancellationToken.None);

        FinnhubApiException thrown = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        thrown.Should().NotBeOfType<FinnhubRateLimitException>();
        thrown.StatusCode.Should().Be(401);
    }

    // R-7
    [Fact]
    public async Task GetQuoteAsync_ShouldStop_WhenTheCallerCancels()
    {
        await fake.ArmFaultAsync(new FaultDirective(QuotePath, DelayMilliseconds: 10_000));
        await using ServiceProvider provider = fake.BuildClient();
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(200));

        Func<Task> act = () => provider.GetRequiredService<IFinnhubMarketDataClient>().GetQuoteAsync("AAPL", cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
