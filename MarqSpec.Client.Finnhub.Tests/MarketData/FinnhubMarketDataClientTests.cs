using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.Tests.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace MarqSpec.Client.Finnhub.Tests.MarketData;

/// <summary>
/// The quote client against a stubbed transport — no API token, no network. Covers the constructor contract this
/// restructure changed and the two outcomes a consumer branches on: a quote, or a rate limit.
/// </summary>
public class FinnhubMarketDataClientTests
{
    private const string Token = "finnhub-token-not-a-secret";

    private static FinnhubMarketDataClient Client(HttpMessageHandler handler) =>
        new(
            new HttpClient(handler),
            TestOptions.Create(new FinnhubOptions { ApiKey = Token, BaseUrl = "https://finnhub.test/api/v1" }),
            NullLogger<FinnhubMarketDataClient>.Instance);

    [Fact]
    public async Task GetQuoteAsync_ShouldMapTheSnapshot_WhenFinnhubResponds()
    {
        StubHandler handler = new()
        {
            Body = """{"c":501.25,"d":1.5,"dp":0.3,"h":502,"l":498.5,"o":499,"pc":499.75,"t":1767225600}""",
        };

        FinnhubQuote? quote = await Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        quote.Should().Be(new FinnhubQuote(
            "SPY", 501.25m, 1.5m, 0.3m, 502m, 498.5m, 499m, 499.75m, DateTimeOffset.FromUnixTimeSeconds(1767225600)));
        handler.LastRequest!.Headers.GetValues("X-Finnhub-Token").Should().ContainSingle().Which.Should().Be(Token);
        handler.LastRequest.RequestUri!.ToString().Should().NotContain(Token).And.Contain("quote?symbol=SPY");
    }

    // gh#34: Finnhub answers a symbol it has no quote for with HTTP 200, zero prices and t = 0. Mapped as-is, that
    // is a price of zero stamped 1970-01-01, which a consumer would take as real. There is no quote: say so.
    [Fact]
    public async Task GetQuoteAsync_ShouldReturnNull_WhenFinnhubHasNoQuoteForTheSymbol()
    {
        StubHandler handler = new()
        {
            Body = """{"c":0,"d":null,"dp":null,"h":0,"l":0,"o":0,"pc":0,"t":0}""",
        };

        FinnhubQuote? quote = await Client(handler).GetQuoteAsync("NOPE", CancellationToken.None);

        quote.Should().BeNull();
    }

    // gh#34: d and dp are the only fields Finnhub sends as null, so they stay nullable even on a real quote.
    [Fact]
    public async Task GetQuoteAsync_ShouldLeaveTheChangeUnset_WhenFinnhubSendsItAsNull()
    {
        StubHandler handler = new()
        {
            Body = """{"c":501.25,"d":null,"dp":null,"h":502,"l":498.5,"o":499,"pc":499.75,"t":1767225600}""",
        };

        FinnhubQuote? quote = await Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        quote.Should().NotBeNull();
        quote!.Change.Should().BeNull();
        quote.PercentChange.Should().BeNull();
        quote.Current.Should().Be(501.25m);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldThrowRateLimitWithRetryAfter_WhenFinnhubReturns429()
    {
        StubHandler handler = new() { Status = HttpStatusCode.TooManyRequests, RetryAfter = TimeSpan.FromSeconds(30) };

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldReadRetryAfterGivenAsADate_WhenFinnhubReturns429()
    {
        ScriptedHandler handler = new(() =>
        {
            HttpResponseMessage response = new(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(40));
            return response;
        });

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().BeCloseTo(TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(3));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task GetQuoteAsync_ShouldThrowApiExceptionWithTheStatus_WhenFinnhubFails(HttpStatusCode status)
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(status));

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.Should().NotBeOfType<FinnhubRateLimitException>();
        exception.StatusCode.Should().Be((int)status);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldThrowApiExceptionWithoutStatus_WhenTheTransportFails()
    {
        ScriptedHandler handler = new(ScriptedHandler.TransportFault());

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.StatusCode.Should().BeNull();
        exception.InnerException.Should().BeOfType<HttpRequestException>();
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldThrowApiException_WhenTheBodyIsEmpty()
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(HttpStatusCode.OK, body: "null"));

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubApiException>()).Which.StatusCode.Should().Be(200);
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldThrowApiException_WhenTheBodyCannotBeRead()
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(HttpStatusCode.OK, body: """{"c":"not a number"}"""));

        Func<Task> act = () => Client(handler).GetQuoteAsync("SPY", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.StatusCode.Should().Be(200);
        exception.InnerException.Should().NotBeNull();
    }

    [Fact]
    public async Task GetQuoteAsync_ShouldKeepTheHostsBaseAddress_WhenOneIsSet()
    {
        StubHandler handler = new()
        {
            Body = """{"c":1,"d":0,"dp":0,"h":1,"l":1,"o":1,"pc":1,"t":1767225600}""",
        };
        HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://proxy.test/finnhub") };
        FinnhubMarketDataClient client = new(
            httpClient,
            TestOptions.Create(new FinnhubOptions { ApiKey = Token, BaseUrl = "https://finnhub.test/api/v1" }),
            NullLogger<FinnhubMarketDataClient>.Instance);

        await client.GetQuoteAsync("SPY", CancellationToken.None);

        handler.LastRequest!.RequestUri!.ToString().Should().StartWith("https://proxy.test/finnhub/quote?symbol=SPY");
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenNoApiKeyIsConfigured()
    {
        Action act = () => _ = new FinnhubMarketDataClient(
            new HttpClient(new StubHandler()),
            TestOptions.Create(new FinnhubOptions { ApiKey = string.Empty }),
            NullLogger<FinnhubMarketDataClient>.Instance);

        act.Should().Throw<InvalidOperationException>().WithMessage("*FINNHUB_API_KEY*");
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = "{}";

        public TimeSpan? RetryAfter { get; set; }

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            HttpResponseMessage response = new(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            };
            if (RetryAfter is { } delay)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
            }

            return Task.FromResult(response);
        }
    }
}
