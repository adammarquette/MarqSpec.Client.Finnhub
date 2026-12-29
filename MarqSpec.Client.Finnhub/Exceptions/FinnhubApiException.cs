namespace MarqSpec.Client.Finnhub.Exceptions;

/// <summary>
/// A Finnhub REST call did not produce a usable answer: Finnhub answered with a non-success status, or no answer
/// arrived at all.
/// </summary>
/// <remarks>
/// <para>
/// One base type, so a consumer can catch "Finnhub failed" without listing transport exception types.
/// <see cref="StatusCode"/> tells the cases apart: a status means Finnhub answered and refused or failed; <c>null</c>
/// means no answer arrived (a transport fault, a timeout, an open circuit), and <see cref="Exception.InnerException"/>
/// says which. A rate limit is the one case with its own type, <see cref="FinnhubRateLimitException"/>, because it
/// is retryable and says nothing about the request being wrong.
/// </para>
/// <para>
/// This exception is thrown only once the resilience pipeline has given up: a transient failure has already been
/// retried (ADR-0005). The caller cancelling is not a failure and still surfaces as
/// <see cref="OperationCanceledException"/>. Messages never contain the API token.
/// </para>
/// </remarks>
public class FinnhubApiException : Exception
{
    /// <summary>Creates the exception.</summary>
    public FinnhubApiException()
        : base("The Finnhub request failed.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public FinnhubApiException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception for a response Finnhub sent.</summary>
    /// <param name="message">The message.</param>
    /// <param name="statusCode">The HTTP status Finnhub answered with.</param>
    public FinnhubApiException(string message, int statusCode)
        : base(message) =>
        StatusCode = statusCode;

    /// <summary>Creates the exception for a request that got no answer.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public FinnhubApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a response Finnhub sent that could not be used.</summary>
    /// <param name="message">The message.</param>
    /// <param name="statusCode">The HTTP status Finnhub answered with.</param>
    /// <param name="innerException">The cause.</param>
    public FinnhubApiException(string message, int statusCode, Exception? innerException)
        : base(message, innerException) =>
        StatusCode = statusCode;

    /// <summary>
    /// The HTTP status Finnhub answered with, or <c>null</c> when no response arrived.
    /// </summary>
    public int? StatusCode { get; }
}
