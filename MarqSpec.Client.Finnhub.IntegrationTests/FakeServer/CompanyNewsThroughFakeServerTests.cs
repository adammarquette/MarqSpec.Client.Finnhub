using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.FakeServer;

/// <summary>
/// <c>GetCompanyNewsAsync</c> (R-2), resolved from <c>AddFinnhubClient</c>, against the fake Finnhub server
/// (gh#34). Written from Finnhub's documented request: <c>symbol</c>, and <c>from</c> and <c>to</c> as
/// <c>YYYY-MM-DD</c>, all required. The fake refuses any other date format, so a mis-formatted date fails here.
/// </summary>
[Collection(FakeFinnhubCollection.Name)]
[Trait("Category", "Integration")]
public sealed class CompanyNewsThroughFakeServerTests(FakeFinnhubFixture fake) : IAsyncLifetime
{
    private const string CompanyNewsPath = "/api/v1/company-news";

    public Task InitializeAsync() => fake.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // R-2, R-6: the articles in the range, as Finnhub sent them.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldReturnTheArticlesInTheRange_AsFinnhubSentThem()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), CancellationToken.None);

        articles.Should().Equal(FakeFinnhubState.CompanyNews["AAPL"].Where(a => a.Id is 8001 or 8002));
    }

    // R-2: both ends of the range are inclusive whole days, so a single day returns that day's news.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldIncludeBothEnds_WhenTheRangeIsOneDay()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 1), CancellationToken.None);

        articles.Select(a => a.Id).Should().Equal(8003);
    }

    // R-2, R-8: symbol and ISO dates on the query, the token only as a header.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldSendSymbolAndIsoDates_AndTheTokenOnlyAsAHeader()
    {
        await using ServiceProvider provider = fake.BuildClient();

        await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31), CancellationToken.None);

        RecordedRequest seen = (await fake.RequestsToAsync(CompanyNewsPath)).Should().ContainSingle().Subject;
        seen.TokenHeader.Should().Be(FakeFinnhubFixture.Token);
        seen.QueryString.Should().Be("?symbol=AAPL&from=2026-01-02&to=2026-01-31")
            .And.NotContain(FakeFinnhubFixture.Token);
    }

    // R-2: a symbol Finnhub has no news for is an empty list, not an error.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldReturnEmpty_WhenTheSymbolHasNoNews()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("MSFT", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), CancellationToken.None);

        articles.Should().BeEmpty();
    }

    // R-9: a rate limit surfaces typed, with the wait Finnhub asked for.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldThrowRateLimit_WithRetryAfter_WhenFinnhubRateLimits()
    {
        await fake.ArmFaultAsync(new FaultDirective(CompanyNewsPath, Status: 429, RetryAfterSeconds: 1, Body: """{"error":"API limit reached."}"""));
        await using ServiceProvider provider = fake.BuildClient();

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
    }

    // R-10: a key the server refuses is an error the caller sees, not an empty feed.
    [Fact]
    public async Task GetCompanyNewsAsync_ShouldThrowApiException_WithTheStatus_WhenFinnhubRejectsTheKey()
    {
        await using ServiceProvider provider = fake.BuildClient(s => s["Finnhub:ApiKey"] = "wrong-placeholder-token");

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>()
            .GetCompanyNewsAsync("AAPL", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), CancellationToken.None);

        FinnhubApiException thrown = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        thrown.Should().NotBeOfType<FinnhubRateLimitException>();
        thrown.StatusCode.Should().Be(401);
    }
}
