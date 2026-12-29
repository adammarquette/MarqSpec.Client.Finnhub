using FluentAssertions;
using MarqSpec.Client.Finnhub.Exceptions;

namespace MarqSpec.Client.Finnhub.Tests.Exceptions;

/// <summary>
/// The error model: one base type a consumer can catch for "Finnhub did not answer usefully", with the rate limit
/// as the one distinct, retryable case beneath it.
/// </summary>
public class FinnhubApiExceptionTests
{
    [Fact]
    public void RateLimitException_ShouldBeAnApiExceptionWith429()
    {
        FinnhubRateLimitException exception = new(TimeSpan.FromSeconds(5));

        exception.Should().BeAssignableTo<FinnhubApiException>();
        exception.StatusCode.Should().Be(429);
        exception.RetryAfter.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ApiException_ShouldCarryTheStatusCode_WhenThereWasAResponse()
    {
        FinnhubApiException exception = new("Finnhub answered HTTP 503.", 503);

        exception.StatusCode.Should().Be(503);
    }

    [Fact]
    public void ApiException_ShouldHaveNoStatusCode_WhenNoResponseArrived()
    {
        FinnhubApiException exception = new("connection reset", new HttpRequestException("reset"));

        exception.StatusCode.Should().BeNull();
        exception.InnerException.Should().BeOfType<HttpRequestException>();
    }
}
