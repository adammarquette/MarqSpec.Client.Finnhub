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

    // HTTP dates carry whole seconds, so the fixed "now" does too: every date-form wait is then exact (gh#31).
    private static readonly DateTimeOffset _now = new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeProvider _clock = new FixedClock(_now);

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
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_now.AddSeconds(8)));

        FinnhubResilience.RetryAfterDelay(response, _clock).Should().Be(TimeSpan.FromSeconds(8));
    }

    [Fact]
    public void RetryAfterDelay_ShouldBeNull_WhenTheDateIsNow()
    {
        using HttpResponseMessage response = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_now));

        FinnhubResilience.RetryAfterDelay(response, _clock).Should().BeNull();
    }

    [Fact]
    public void ShouldRetry_ShouldRefuse_WhenADateAsksForOneSecondMoreThanTheCap()
    {
        using HttpResponseMessage atCap = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_now + _maxDelay));
        using HttpResponseMessage overCap = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_now + _maxDelay + TimeSpan.FromSeconds(1)));

        FinnhubResilience.ShouldRetry(null, atCap, _maxDelay, _clock).Should().BeTrue();
        FinnhubResilience.ShouldRetry(null, overCap, _maxDelay, _clock).Should().BeFalse();
    }

    [Fact]
    public void RetryAfterDelay_ShouldBeNull_WhenAbsentOrAlreadyPast()
    {
        using HttpResponseMessage none = Response(HttpStatusCode.TooManyRequests);
        using HttpResponseMessage past = Response(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(_now.AddSeconds(-5)));
        using HttpResponseMessage notRateLimited = Response(
            HttpStatusCode.ServiceUnavailable, new RetryConditionHeaderValue(TimeSpan.FromSeconds(3)));

        FinnhubResilience.RetryAfterDelay(none).Should().BeNull();
        FinnhubResilience.RetryAfterDelay(past, _clock).Should().BeNull();
        FinnhubResilience.RetryAfterDelay(notRateLimited).Should().Be(TimeSpan.FromSeconds(3),
            "a 503 may carry Retry-After too, and Finnhub's ask is honoured there as well");
    }

    /// <summary>A clock stopped at one instant.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
