using System.Net;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.Exceptions;
using Polly;
using Refit;

namespace MarqSpec.Client.Finnhub.Api.Rest;

/// <summary>
/// What both REST clients share: building the Refit proxy over the injected <see cref="HttpClient"/>, and turning
/// whatever came back into a result or the error model (<see cref="FinnhubApiException"/>).
/// </summary>
internal static class FinnhubRest
{
    /// <summary>The header Finnhub reads the token from. REST never sends it any other way.</summary>
    internal const string TokenHeader = "X-Finnhub-Token";

    /// <summary>
    /// Creates the Refit proxy over the client. The options' <see cref="FinnhubOptions.BaseUrl"/> becomes the
    /// client's base address when the host has not set one.
    /// </summary>
    internal static IFinnhubRestApi CreateApi(HttpClient httpClient, FinnhubOptions options)
    {
        httpClient.BaseAddress ??= new Uri(options.BaseUrl.TrimEnd('/'), UriKind.Absolute);
        return RestService.ForGenerated<IFinnhubRestApi>(httpClient, FinnhubJsonContext.Default);
    }

    /// <summary>
    /// Runs a call and returns the response Finnhub sent. A request that got no answer — a transport fault, a
    /// timed-out attempt, an open circuit, a client timeout — becomes <see cref="FinnhubApiException"/> with no
    /// status, whether Refit throws it or reports it on the response; the caller's own cancellation stays
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    internal static async Task<IApiResponse<T>> SendAsync<T>(
        Func<Task<IApiResponse<T>>> call, string description, CancellationToken cancellationToken)
    {
        IApiResponse<T> response;
        try
        {
            response = await call();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsNoAnswer(exception))
        {
            throw NoAnswer(description, exception);
        }

        if (response.IsReceived)
        {
            return response;
        }

        Exception? cause = response.HasRequestError(out ApiRequestException? requestError)
            ? requestError.InnerException ?? requestError
            : response.Error;
        response.Dispose();

        cancellationToken.ThrowIfCancellationRequested();
        throw cause is null ? new FinnhubApiException($"{description} got no answer from Finnhub.") : NoAnswer(description, cause);
    }

    /// <summary>The HTTP status of a received response.</summary>
    internal static int Status(IApiResponse response) => (int)response.StatusCode.GetValueOrDefault();

    /// <summary>
    /// Throws the error model for a non-success response: <see cref="FinnhubRateLimitException"/> for 429 (with
    /// its <c>Retry-After</c>, delta or date), else <see cref="FinnhubApiException"/> carrying the status.
    /// </summary>
    internal static void ThrowIfFailed<T>(IApiResponse<T> response, string description)
    {
        int status = Status(response);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new FinnhubRateLimitException(FinnhubResilience.RetryAfterDelay(response.Headers?.RetryAfter));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new FinnhubApiException($"{description} failed: Finnhub answered HTTP {status}.", status);
        }

        if (response.Error is { } error)
        {
            throw new FinnhubApiException($"{description} returned a body that could not be read.", status, error);
        }
    }

    private static FinnhubApiException NoAnswer(string description, Exception cause) =>
        new($"{description} got no answer from Finnhub.", cause);

    private static bool IsNoAnswer(Exception exception) =>
        exception is HttpRequestException or TaskCanceledException or ExecutionRejectedException;
}
