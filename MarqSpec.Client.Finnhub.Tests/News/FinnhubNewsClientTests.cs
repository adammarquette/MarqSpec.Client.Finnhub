using System.Net;
using System.Text;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.Tests.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace MarqSpec.Client.Finnhub.Tests.News;

/// <summary>
/// The Finnhub news client, driven entirely against a stubbed transport — no API token, no network. Two things it
/// must get right: the token authenticates via a header (never the URL, where it would leak), and a provider
/// error surfaces to the caller rather than being swallowed.
/// </summary>
public class FinnhubNewsClientTests
{
    private const string Token = "finnhub-token-not-a-secret";

    private static FinnhubNewsClient Client(HttpMessageHandler handler, string? baseUrl = null) =>
        new(
            new HttpClient(handler),
            TestOptions.Create(new FinnhubOptions { ApiKey = Token, BaseUrl = baseUrl ?? "https://finnhub.test/api/v1" }),
            NullLogger<FinnhubNewsClient>.Instance);

    private const string TwoArticles = """
        [
          {"category":"general","datetime":1596589501,"headline":"Fed holds rates","id":1,"related":"SPY,QQQ","source":"Reuters","summary":"Rates unchanged.","url":"https://ex.com/a"},
          {"category":"general","datetime":1596600000,"headline":"Crude draws","id":2,"related":"","source":"EIA","summary":"Larger draw.","url":"https://ex.com/b"}
        ]
        """;

    [Fact]
    public async Task GetMarketNewsAsync_ShouldReturnMappedArticles_WhenFinnhubResponds()
    {
        FinnhubNewsClient client = Client(new StubHandler { Body = TwoArticles });

        IReadOnlyList<FinnhubNewsArticle> articles = await client.GetMarketNewsAsync("general", CancellationToken.None);

        articles.Should().HaveCount(2);
        articles[0].Headline.Should().Be("Fed holds rates");
        articles[0].Datetime.Should().Be(1596589501);
        articles[0].Related.Should().Be("SPY,QQQ");
        articles[0].Url.Should().Be("https://ex.com/a");
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldSendTheTokenAsAHeader_NeverInTheUrl()
    {
        StubHandler handler = new() { Body = "[]" };

        await Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        handler.LastRequest!.Headers.GetValues("X-Finnhub-Token").Should().ContainSingle().Which.Should().Be(Token);
        handler.LastRequest.RequestUri!.ToString().Should().NotContain(Token, "a token in the URL leaks into logs and proxies");
        handler.LastRequest.RequestUri.ToString().Should().Contain("category=general");
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldReturnEmpty_WhenFinnhubReturnsNull()
    {
        // Finnhub can answer 200 with a literal `null` body; that is "no news", not a crash.
        FinnhubNewsClient client = Client(new StubHandler { Body = "null" });

        (await client.GetMarketNewsAsync("general", CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowRateLimitWithRetryAfter_WhenFinnhubReturns429()
    {
        // Defect 1 (gh#27): news used to surface a 429 as a plain HttpRequestException while quotes threw the typed
        // rate-limit exception. Both endpoints now report a rate limit the same way.
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(20)));

        Func<Task> act = () => Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubRateLimitException exception = (await act.Should().ThrowAsync<FinnhubRateLimitException>()).Which;
        exception.StatusCode.Should().Be(429);
        exception.RetryAfter.Should().Be(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GetMarketNewsAsync_ShouldThrowApiExceptionWithTheStatus_WhenFinnhubFails(HttpStatusCode status)
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(status, body: """{"error":"no"}"""));

        Func<Task> act = () => Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.Should().NotBeOfType<FinnhubRateLimitException>();
        exception.StatusCode.Should().Be((int)status);
        exception.Message.Should().NotContain(Token);
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowApiExceptionWithoutStatus_WhenTheTransportFails()
    {
        ScriptedHandler handler = new(ScriptedHandler.TransportFault());

        Func<Task> act = () => Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.StatusCode.Should().BeNull();
        exception.InnerException.Should().BeOfType<HttpRequestException>();
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowApiException_WhenTheBodyCannotBeRead()
    {
        // A 200 with a body that is not news must not read as "no news".
        ScriptedHandler handler = new(ScriptedHandler.Status(HttpStatusCode.OK, body: "{not json"));

        Func<Task> act = () => Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.StatusCode.Should().Be(200);
        exception.InnerException.Should().NotBeNull();
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldKeepTheHostsBaseAddress_WhenOneIsSet()
    {
        StubHandler handler = new() { Body = "[]" };
        HttpClient httpClient = new(handler) { BaseAddress = new Uri("https://proxy.test/finnhub") };
        FinnhubNewsClient client = new(
            httpClient,
            TestOptions.Create(new FinnhubOptions { ApiKey = Token, BaseUrl = "https://finnhub.test/api/v1" }),
            NullLogger<FinnhubNewsClient>.Instance);

        await client.GetMarketNewsAsync("general", CancellationToken.None);

        handler.LastRequest!.RequestUri!.ToString().Should().StartWith("https://proxy.test/finnhub/news?category=general");
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowOperationCanceled_WhenTheCallerCancels()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();

        Func<Task> act = () => Client(new StubHandler()).GetMarketNewsAsync("general", cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // --- minId (gh#34): only news after an id Finnhub has already sent ---

    [Fact]
    public async Task GetMarketNewsAsync_ShouldSendMinId_WhenTheCallerGivesOne()
    {
        StubHandler handler = new() { Body = "[]" };

        await Client(handler).GetMarketNewsAsync("general", 7000, CancellationToken.None);

        handler.LastRequest!.RequestUri!.Query.Should().Be("?category=general&minId=7000");
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldSendNoMinId_WhenTheCallerGivesNone()
    {
        StubHandler handler = new() { Body = "[]" };

        await Client(handler).GetMarketNewsAsync("general", CancellationToken.None);

        handler.LastRequest!.RequestUri!.Query.Should().Be("?category=general");
    }

    [Fact]
    public async Task GetMarketNewsAsync_ShouldRefuseANegativeMinId_BeforeAnyRequest()
    {
        StubHandler handler = new() { Body = "[]" };

        Func<Task> act = () => Client(handler).GetMarketNewsAsync("general", -1, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>().WithParameterName("minId");
        handler.LastRequest.Should().BeNull();
    }

    // --- Company news (gh#34, R-2) ---

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldReturnMappedArticles_WhenFinnhubResponds()
    {
        FinnhubNewsClient client = Client(new StubHandler { Body = TwoArticles });

        IReadOnlyList<FinnhubNewsArticle> articles = await client.GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        articles.Select(a => a.Id).Should().Equal(1, 2);
        articles[0].Headline.Should().Be("Fed holds rates");
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldSendSymbolAndIsoDates_AndTheTokenOnlyAsAHeader()
    {
        StubHandler handler = new() { Body = "[]" };

        await Client(handler).GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        Uri uri = handler.LastRequest!.RequestUri!;
        uri.AbsolutePath.Should().Be("/api/v1/company-news");
        uri.Query.Should().Be("?symbol=AAPL&from=2026-01-02&to=2026-01-31");
        uri.ToString().Should().NotContain(Token);
        handler.LastRequest.Headers.GetValues("X-Finnhub-Token").Should().ContainSingle().Which.Should().Be(Token);
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldWriteDatesTheSameWay_WhateverTheCurrentCulture()
    {
        StubHandler handler = new() { Body = "[]" };
        System.Globalization.CultureInfo saved = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
        try
        {
            await Client(handler).GetCompanyNewsAsync(
                "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 2), CancellationToken.None);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }

        handler.LastRequest!.RequestUri!.Query.Should().Be("?symbol=AAPL&from=2026-01-02&to=2026-01-02");
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldRefuseARangeThatEndsBeforeItStarts_BeforeAnyRequest()
    {
        StubHandler handler = new() { Body = "[]" };

        Func<Task> act = () => Client(handler).GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 31), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("to");
        handler.LastRequest.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task GetCompanyNewsAsync_ShouldRefuseABlankSymbol_BeforeAnyRequest(string symbol)
    {
        StubHandler handler = new() { Body = "[]" };

        Func<Task> act = () => Client(handler).GetCompanyNewsAsync(
            symbol, new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName("symbol");
        handler.LastRequest.Should().BeNull();
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldReturnEmpty_WhenFinnhubReturnsNull()
    {
        FinnhubNewsClient client = Client(new StubHandler { Body = "null" });

        (await client.GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldThrowRateLimitWithRetryAfter_WhenFinnhubReturns429()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(20)));

        Func<Task> act = () => Client(handler).GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldThrowApiExceptionWithTheStatus_WhenFinnhubFails()
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(HttpStatusCode.Forbidden, body: """{"error":"no"}"""));

        Func<Task> act = () => Client(handler).GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        FinnhubApiException exception = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        exception.Should().NotBeOfType<FinnhubRateLimitException>();
        exception.StatusCode.Should().Be(403);
    }

    [Fact]
    public async Task GetCompanyNewsAsync_ShouldThrowApiExceptionWithoutStatus_WhenTheTransportFails()
    {
        ScriptedHandler handler = new(ScriptedHandler.TransportFault());

        Func<Task> act = () => Client(handler).GetCompanyNewsAsync(
            "AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubApiException>()).Which.StatusCode.Should().BeNull();
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenNoApiKeyIsConfigured()
    {
        Action act = () => _ = new FinnhubNewsClient(
            new HttpClient(new StubHandler()),
            TestOptions.Create(new FinnhubOptions { ApiKey = " " }),
            NullLogger<FinnhubNewsClient>.Instance);

        act.Should().Throw<InvalidOperationException>();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public string Body { get; set; } = "[]";

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
                RequestMessage = request,
            });
        }
    }
}
