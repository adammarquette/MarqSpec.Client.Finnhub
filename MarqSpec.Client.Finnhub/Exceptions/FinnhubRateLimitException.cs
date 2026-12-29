namespace MarqSpec.Client.Finnhub.Exceptions;

/// <summary>
/// Finnhub refused the call because the API rate limit was hit (HTTP 429), on any REST endpoint.
/// </summary>
/// <remarks>
/// A distinct type rather than a status code the caller must pattern-match on: a rate limit is <b>retryable</b> and
/// says nothing about the request being wrong, whereas a 400 or a 401 is permanent and needs an operator. Callers
/// degrade to another source on this one and stop on the others, so the difference has to be expressible without
/// string-matching an exception message. It is still a <see cref="FinnhubApiException"/>, with
/// <see cref="FinnhubApiException.StatusCode"/> 429, so one catch covers every REST failure.
/// <para>
/// The client has already retried a 429 whose wait fits under <c>RetryOptions.MaxDelay</c>; one that asks for
/// longer surfaces at once, with <see cref="RetryAfter"/> set, so the consumer decides whether to wait.
/// </para>
/// </remarks>
public sealed class FinnhubRateLimitException : FinnhubApiException
{
    private const string DefaultMessage = "Finnhub refused the request: the API rate limit was exceeded (HTTP 429).";
    private const int TooManyRequests = 429;

    /// <summary>Creates the exception.</summary>
    /// <param name="retryAfter">How long Finnhub asked the caller to wait, when it said.</param>
    public FinnhubRateLimitException(TimeSpan? retryAfter = null)
        : base(DefaultMessage, TooManyRequests) =>
        RetryAfter = retryAfter;

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public FinnhubRateLimitException(string message)
        : base(message, TooManyRequests)
    {
    }

    /// <summary>Creates the exception with a message and inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public FinnhubRateLimitException(string message, Exception innerException)
        : base(message, TooManyRequests, innerException)
    {
    }

    /// <summary>Creates the exception.</summary>
    public FinnhubRateLimitException()
        : base(DefaultMessage, TooManyRequests)
    {
    }

    /// <summary>How long to wait before retrying, when Finnhub said so via <c>Retry-After</c>.</summary>
    public TimeSpan? RetryAfter { get; }
}
