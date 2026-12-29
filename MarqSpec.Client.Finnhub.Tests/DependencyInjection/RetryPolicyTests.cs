using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using MarqSpec.Client.Finnhub.DependencyInjection;
using Polly.Timeout;

namespace MarqSpec.Client.Finnhub.Tests.DependencyInjection;

/// <summary>
/// The two decisions the retry strategy makes — whether to retry an outcome, and how long to wait — as plain
/// functions, so the edges (a Retry-After as a date, one just over the cap) are tested without waiting on a clock.
/// </summary>
public class RetryPolicyTests
{
    private static readonly TimeSpan _maxDelay = TimeSpan.FromSeconds(10);

    private static HttpResponseMessage Response(HttpStatusCode status, RetryConditionHeaderValue? retryAfter = null)
    {
        HttpResponseMessage response = new(status);
        response.Headers.RetryAfter = retryAfter;
        return response;
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public void ShouldRetry_ShouldBeTrue_ForTransientStatuses(HttpStatusCode status)
    {
        using HttpResponseMessage response = Response(status);

        FinnhubResilience.ShouldRetry(null, response, _maxDelay).Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public void ShouldRetry_ShouldBeFalse_ForSuccessAndRefusals(HttpStatusCode status)
    {
        using HttpResponseMessage response = Response(status);

        FinnhubResilience.ShouldRetry(null, response, _maxDelay).Should().BeFalse();
    }

    [Fact]
    public void ShouldRetry_ShouldBeTrue_ForTransportFaultsAndAttemptTimeouts()
    {
        FinnhubResilience.ShouldRetry(new HttpRequestException("reset"), null, _maxDelay).Should().BeTrue();
        FinnhubResilience.ShouldRetry(new TimeoutRejectedException(), null, _maxDelay).Should().BeTrue();
    }

    [Fact]
    public void ShouldRetry_ShouldBeFalse_ForOtherExceptions()
    {
        FinnhubResilience.ShouldRetry(new InvalidOperationException(), null, _maxDelay).Should().BeFalse();
    }

    [Fact]
    public void ShouldRetry_ShouldBeFalse_WhenRetryAfterExceedsTheCap()
    {
        using HttpResponseMessage response = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromSeconds(11)));

        FinnhubResilience.ShouldRetry(null, response, _maxDelay).Should().BeFalse();
    }

    [Fact]
    public void ShouldRetry_ShouldBeTrue_WhenRetryAfterEqualsTheCap()
    {
        using HttpResponseMessage response = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_maxDelay));

        FinnhubResilience.ShouldRetry(null, response, _maxDelay).Should().BeTrue();
    }

    [Fact]
    public void RetryAfterDelay_ShouldReadTheDelta()
    {
        using HttpResponseMessage response = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromSeconds(4)));

        FinnhubResilience.RetryAfterDelay(response).Should().Be(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void RetryAfterDelay_ShouldReadADate_AsTheTimeLeftUntilIt()
    {
        using HttpResponseMessage response = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(8)));

        FinnhubResilience.RetryAfterDelay(response).Should().BeCloseTo(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void RetryAfterDelay_ShouldBeNull_WhenAbsentOrAlreadyPast()
    {
        using HttpResponseMessage none = Response(HttpStatusCode.TooManyRequests);
        using HttpResponseMessage past = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(-5)));
        using HttpResponseMessage notRateLimited = Response(
            HttpStatusCode.ServiceUnavailable, new RetryConditionHeaderValue(TimeSpan.FromSeconds(3)));

        FinnhubResilience.RetryAfterDelay(none).Should().BeNull();
        FinnhubResilience.RetryAfterDelay(past).Should().BeNull();
        FinnhubResilience.RetryAfterDelay(notRateLimited).Should().Be(TimeSpan.FromSeconds(3),
            "a 503 may carry Retry-After too, and Finnhub's ask is honoured there as well");
    }
}
