using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.FakeServer;

/// <summary>
/// The news client, resolved from <c>AddFinnhubClient</c>, against the fake Finnhub server (gh#26). Every token
/// assertion reads what the server recorded, so a client cannot pass by misreporting what it sent.
/// </summary>
[Collection(FakeFinnhubCollection.Name)]
[Trait("Category", "Integration")]
public sealed class NewsThroughFakeServerTests(FakeFinnhubFixture fake) : IAsyncLifetime
{
    private const string NewsPath = "/api/v1/news";

    public Task InitializeAsync() => fake.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // R-1, R-6
    [Fact]
    public async Task GetMarketNewsAsync_ShouldReturnTheArticlesForTheCategory_AsFinnhubSentThem()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", CancellationToken.None);

        articles.Should().Equal(FakeFinnhubState.News["general"]);
        articles[1].Related.Should().Be("SPY,TLT");
        articles[0].Datetime.Should().Be(1767225600);
    }

    // R-1
    [Fact]
    public async Task GetMarketNewsAsync_ShouldReturnEmpty_WhenTheCategoryHasNoArticles()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("merger", CancellationToken.None);

        articles.Should().BeEmpty();
    }

    // gh#34: minId keeps only the articles after an id the caller has already seen, so a poller does not refetch
    // the page it already holds.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldReturnOnlyNewerArticles_WhenGivenMinId()
    {
        await using ServiceProvider provider = fake.BuildClient();

        IReadOnlyList<FinnhubNewsArticle> articles = await provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", 7000, CancellationToken.None);

        articles.Select(a => a.Id).Should().Equal(7001);
        (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle()
            .Which.QueryString.Should().Be("?category=general&minId=7000");
    }

    // gh#34: without minId nothing extra goes on the wire.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldSendNoMinId_WhenTheCallerGivesNone()
    {
        await using ServiceProvider provider = fake.BuildClient();

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle()
            .Which.QueryString.Should().Be("?category=general");
    }

    // R-8: header, never a query-string parameter.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldSendTheTokenAsAHeader_AndNeverInTheUrl()
    {
        await using ServiceProvider provider = fake.BuildClient();

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("forex", CancellationToken.None);

        RecordedRequest seen = (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle().Subject;
        seen.TokenHeader.Should().Be(FakeFinnhubFixture.Token);
        seen.QueryString.Should().Be("?category=forex").And.NotContain(FakeFinnhubFixture.Token);
    }

    // The tier's own guard: a real key in the developer's shell is never sent, not even to the fake.
    //
    // This sets a process-wide environment variable. That is safe only while two things hold: every fake-server
    // test runs in the one serial "fake-finnhub" collection, so nothing reads the variable while it is changed; and
    // the live tier reads its key once, at discovery, before any test runs (LiveFinnhubCredentials). A new collection
    // that runs in parallel and reads FINNHUB_API_KEY must not be added without moving this test out of process.
    [Fact]
    public async Task BuildClient_ShouldSendThePlaceholderToken_EvenWhenTheEnvironmentHoldsAKey()
    {
        string? previous = Environment.GetEnvironmentVariable("FINNHUB_API_KEY");
        Environment.SetEnvironmentVariable("FINNHUB_API_KEY", "shell-key-that-must-not-be-sent");
        try
        {
            await using ServiceProvider provider = fake.BuildClient();
            await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FINNHUB_API_KEY", previous);
        }

        RecordedRequest seen = (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle().Subject;
        seen.TokenHeader.Should().Be(FakeFinnhubFixture.Token);
    }

    // R-9, R-10: a rate limit surfaces typed, with the wait Finnhub asked for; it is never swallowed into an empty
    // list. The 1-second Retry-After is above the fixture's MaxDelay, so the handler does not retry it (ADR-0005).
    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowRateLimit_WithRetryAfter_WhenFinnhubRateLimits()
    {
        await fake.ArmFaultAsync(new FaultDirective(NewsPath, Status: 429, RetryAfterSeconds: 1, Body: """{"error":"API limit reached."}"""));
        await using ServiceProvider provider = fake.BuildClient();

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubRateLimitException thrown = (await act.Should().ThrowAsync<FinnhubRateLimitException>()).Which;
        thrown.StatusCode.Should().Be(429);
        thrown.RetryAfter.Should().Be(TimeSpan.FromSeconds(1));
        (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle();
    }

    // R-10: a server error is retried once (the fixture's MaxRetries), then surfaces with its status.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowApiException_WithTheStatus_WhenFinnhubFails()
    {
        await fake.ArmFaultAsync(new FaultDirective(NewsPath, Status: 502));
        await using ServiceProvider provider = fake.BuildClient();

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", CancellationToken.None);

        FinnhubApiException thrown = (await act.Should().ThrowAsync<FinnhubApiException>()).Which;
        thrown.Should().NotBeOfType<FinnhubRateLimitException>();
        thrown.StatusCode.Should().Be(502);
        (await fake.RequestsToAsync(NewsPath)).Should().HaveCount(2);
    }

    // R-10: a key the server refuses is an error the caller sees, not an empty feed, and is never retried.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldThrowApiException_WithTheStatus_WhenFinnhubRejectsTheKey()
    {
        await using ServiceProvider provider = fake.BuildClient(s => s["Finnhub:ApiKey"] = "wrong-placeholder-token");

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>()
            .GetMarketNewsAsync("general", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubApiException>()).Which.StatusCode.Should().Be(401);
        (await fake.RequestsToAsync(NewsPath)).Should().ContainSingle().Which.TokenHeader.Should().Be("wrong-placeholder-token");
    }

    // R-7: the caller's token cancels an in-flight call.
    [Fact]
    public async Task GetMarketNewsAsync_ShouldStop_WhenTheCallerCancels()
    {
        await fake.ArmFaultAsync(new FaultDirective(NewsPath, DelayMilliseconds: 10_000));
        await using ServiceProvider provider = fake.BuildClient();
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(200));

        Func<Task> act = () => provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
