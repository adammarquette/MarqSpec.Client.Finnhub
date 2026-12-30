using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.Tests.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.Tests.DependencyInjection;

/// <summary>
/// The resilience pipeline <see cref="ServiceCollectionExtensions.AddFinnhubClient"/> puts in front of both REST
/// clients, driven end to end through DI with a scripted primary handler. Every REST call here is a GET, so a
/// replay is harmless; what matters is which failures are retried, how many times, and what the caller sees when
/// retrying stops.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class ResilienceTests : IDisposable
{
    public ResilienceTests() => ClearEnvironment();

    public void Dispose() => ClearEnvironment();

    private static void ClearEnvironment()
    {
        Environment.SetEnvironmentVariable(FinnhubOptions.ApiKeyEnvironmentVariable, null);
        Environment.SetEnvironmentVariable("Finnhub__ApiKey", null);
    }

    private static ServiceProvider Provider(
        ScriptedHandler handler, int maxRetries = 3, string? totalTimeout = null, TimeProvider? clock = null)
    {
        Dictionary<string, string?> settings = new()
        {
            ["Finnhub:ApiKey"] = "token-not-a-secret",
            ["Finnhub:BaseUrl"] = "https://finnhub.test/api/v1",
            ["Finnhub:RetryOptions:MaxRetries"] = maxRetries.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Finnhub:RetryOptions:InitialDelay"] = "00:00:00.001",
            ["Finnhub:RetryOptions:MaxDelay"] = "00:00:02",
        };
        if (totalTimeout is not null)
        {
            settings["Finnhub:RetryOptions:TotalTimeout"] = totalTimeout;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        ServiceCollection services = new();
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }

        services.AddFinnhubClient(configuration);
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => handler));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task News_ShouldRetryAndSucceed_WhenFinnhubFailsTransiently()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable),
            ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable),
            ScriptedHandler.Status(HttpStatusCode.OK, body: "[]"));
        using ServiceProvider provider = Provider(handler);

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        handler.Calls.Should().Be(3);
    }

    [Fact]
    public async Task Quote_ShouldRetryAndSucceed_WhenTheTransportFailsOnce()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.TransportFault(),
            ScriptedHandler.Status(
                HttpStatusCode.OK,
                body: """{"c":1,"d":0,"dp":0,"h":1,"l":1,"o":1,"pc":1,"t":1767225600}"""));
        using ServiceProvider provider = Provider(handler);

        await provider.GetRequiredService<IFinnhubMarketDataClient>().GetQuoteAsync("SPY", CancellationToken.None);

        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task News_ShouldStopAfterMaxRetries_AndReportTheLastStatus()
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable));
        using ServiceProvider provider = Provider(handler, maxRetries: 2);

        Func<Task> act = () =>
            provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubApiException>()).Which.StatusCode.Should().Be(503);
        handler.Calls.Should().Be(3, "one attempt plus two retries");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Quote_ShouldNotRetry_WhenTheRequestItselfIsRefused(HttpStatusCode status)
    {
        ScriptedHandler handler = new(ScriptedHandler.Status(status));
        using ServiceProvider provider = Provider(handler);

        Func<Task> act = () =>
            provider.GetRequiredService<IFinnhubMarketDataClient>().GetQuoteAsync("SPY", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubApiException>()).Which.StatusCode.Should().Be((int)status);
        handler.Calls.Should().Be(1, "a refused request fails the same way every time");
    }

    [Fact]
    public async Task News_ShouldRetryA429_WhenFinnhubGivesNoRetryAfter()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.TooManyRequests),
            ScriptedHandler.Status(HttpStatusCode.OK, body: "[]"));
        using ServiceProvider provider = Provider(handler);

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task News_ShouldWaitOutRetryAfter_WhenItFitsUnderMaxDelay()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(1)),
            ScriptedHandler.Status(HttpStatusCode.OK, body: "[]"));
        using ServiceProvider provider = Provider(handler);
        Stopwatch elapsed = Stopwatch.StartNew();

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        handler.Calls.Should().Be(2);
        elapsed.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900), "Finnhub asked for a second");
    }

    [Fact]
    public async Task Quote_ShouldSurfaceTheRateLimit_WhenRetryAfterExceedsMaxDelay()
    {
        // Waiting a minute inside a library call is a policy decision; the consumer gets the RetryAfter and decides.
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(60)));
        using ServiceProvider provider = Provider(handler);

        Func<Task> act = () =>
            provider.GetRequiredService<IFinnhubMarketDataClient>().GetQuoteAsync("SPY", CancellationToken.None);

        (await act.Should().ThrowAsync<FinnhubRateLimitException>())
            .Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(60));
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task EveryAttempt_ShouldCarryTheTokenAsAHeader_NeverInTheUrl()
    {
        ScriptedHandler handler = new(
            ScriptedHandler.Status(HttpStatusCode.BadGateway),
            ScriptedHandler.Status(HttpStatusCode.OK, body: "[]"));
        using ServiceProvider provider = Provider(handler);

        await provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        handler.Requests.Should().HaveCount(2).And.AllSatisfy(request =>
        {
            request.Headers.GetValues("X-Finnhub-Token").Should().ContainSingle().Which.Should().Be("token-not-a-secret");
            request.RequestUri!.ToString().Should().NotContain("token-not-a-secret")
                .And.StartWith("https://finnhub.test/api/v1/news?category=general");
        });
    }

    [Theory]
    [InlineData(nameof(IFinnhubNewsClient))]
    [InlineData(nameof(IFinnhubMarketDataClient))]
    public void TotalTimeout_ShouldReachEachClientsResiliencePipeline(string clientName)
    {
        using ServiceProvider provider = Provider(
            new ScriptedHandler(ScriptedHandler.Status(HttpStatusCode.OK)), totalTimeout: "00:00:45");

        Microsoft.Extensions.Http.Resilience.HttpStandardResilienceOptions standard = provider
            .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<
                Microsoft.Extensions.Http.Resilience.HttpStandardResilienceOptions>>()
            .Get($"{clientName}-standard");

        standard.TotalRequestTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(45));
        standard.AttemptTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task News_ShouldReadADateRetryAfter_OnTheHostsClock()
    {
        // gh#31: a date-form Retry-After is read against the host's registered TimeProvider. On a clock stopped at
        // `now`, a date 5 s ahead is over the 2 s MaxDelay, so the 429 surfaces without a retry. Read against the
        // system clock instead, the same date is long past, so it would be retried and the second answer would win.
        DateTimeOffset now = new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
        ScriptedHandler handler = new(
            () =>
            {
                HttpResponseMessage response = new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
                response.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddSeconds(5));
                return response;
            },
            ScriptedHandler.Status(HttpStatusCode.OK, "[]"));
        using ServiceProvider provider = Provider(handler, clock: new StoppedClock(now));

        Func<Task> act = () =>
            provider.GetRequiredService<IFinnhubNewsClient>().GetMarketNewsAsync("general", CancellationToken.None);

        await act.Should().ThrowAsync<FinnhubRateLimitException>();
        handler.Calls.Should().Be(1, "the wait is over MaxDelay by the host's clock, so it is not retried");
    }

    [Fact]
    public void RetryOptions_ShouldBindFromTheFinnhubSection()
    {
        using ServiceProvider provider = Provider(new ScriptedHandler(ScriptedHandler.Status(HttpStatusCode.OK)), maxRetries: 5);

        RetryOptions retry = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<FinnhubOptions>>().Value.RetryOptions;

        retry.MaxRetries.Should().Be(5);
        retry.InitialDelay.Should().Be(TimeSpan.FromMilliseconds(1));
        retry.MaxDelay.Should().Be(TimeSpan.FromSeconds(2));
    }

    /// <summary>A clock stopped at one instant.</summary>
    private sealed class StoppedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
