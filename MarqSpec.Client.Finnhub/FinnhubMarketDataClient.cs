using System.Net;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Api.Rest;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub;

/// <summary>
/// A typed, async client for Finnhub's quote REST API. Data-only: quotes, nothing else — no account, no execution.
/// </summary>
/// <remarks>
/// <b>A rate limit is a distinct outcome, not a status code.</b> HTTP 429 surfaces as
/// <see cref="FinnhubRateLimitException"/> — retryable, and nothing to do with the request being wrong — while any
/// other failure surfaces as <see cref="FinnhubApiException"/> with its status, or with none when no answer
/// arrived. A consumer degrades to another source on the first and stops on a refusal, and it should not have to
/// string-match a message to tell them apart. Registered through <c>AddFinnhubClient</c>, transient failures are
/// retried first (ADR-0005).
/// <para>
/// <b>No quote is not an error.</b> Finnhub answers a symbol it has no quote for with HTTP 200 and an empty snapshot;
/// <see cref="GetQuoteAsync"/> returns <see langword="null"/> for it rather than a zero price.
/// </para>
/// </remarks>
public sealed partial class FinnhubMarketDataClient : IFinnhubMarketDataClient
{
    private readonly IFinnhubRestApi _api;
    private readonly FinnhubOptions _options;
    private readonly ILogger<FinnhubMarketDataClient> _logger;

    /// <summary>Creates the client.</summary>
    /// <param name="httpClient">
    /// The HTTP client (injected, so handlers and timeouts are the host's to configure). When its base address is
    /// unset, <see cref="FinnhubOptions.BaseUrl"/> is used.
    /// </param>
    /// <param name="options">The Finnhub configuration, including the API token.</param>
    /// <param name="logger">The logger. Never handed the token.</param>
    /// <exception cref="InvalidOperationException">
    /// The configuration is invalid, e.g. no API token, and the options were built by hand.
    /// </exception>
    /// <exception cref="OptionsValidationException">
    /// The configuration is invalid and the options came from <c>AddFinnhubClient</c>: its validator runs when
    /// <c>options.Value</c> is read, before this constructor's own check (and at host start).
    /// </exception>
    public FinnhubMarketDataClient(
        HttpClient httpClient, IOptions<FinnhubOptions> options, ILogger<FinnhubMarketDataClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _logger = logger;

        _options.Validate();
        _api = FinnhubRest.CreateApi(httpClient, _options);
    }

    /// <inheritdoc />
    public async Task<FinnhubQuote?> GetQuoteAsync(string symbol, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);

        string description = $"Finnhub quote for '{symbol}'";

        LogRequesting(symbol);
        using Refit.IApiResponse<FinnhubQuotePayload?> response = await FinnhubRest.SendAsync(
            () => _api.GetQuoteAsync(symbol, _options.ApiKey, cancellationToken), description, cancellationToken);

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            LogRateLimited(symbol, FinnhubResilience.RetryAfterDelay(response.Headers?.RetryAfter));
        }
        else if (!response.IsSuccessStatusCode)
        {
            LogRequestFailed(symbol, FinnhubRest.Status(response));
        }

        FinnhubRest.ThrowIfFailed(response, description);

        FinnhubQuotePayload payload = response.Content
            ?? throw new FinnhubApiException($"{description} returned no quote body.", FinnhubRest.Status(response));

        // Finnhub answers a symbol it has no quote for with HTTP 200, zero prices and t = 0 (observed, not
        // documented; the live tier checks it, gh#36). A snapshot with no time is no snapshot: mapping it would hand
        // the caller a price of zero stamped 1970-01-01 (ADR-0007).
        if (payload.T <= 0)
        {
            LogNoQuote(symbol);
            return null;
        }

        return new FinnhubQuote(
            symbol,
            payload.C,
            payload.D,
            payload.Dp,
            payload.H,
            payload.L,
            payload.O,
            payload.Pc,
            DateTimeOffset.FromUnixTimeSeconds(payload.T));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Requesting Finnhub quote for {Symbol}")]
    private partial void LogRequesting(string symbol);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub rate-limited the quote for {Symbol}; Retry-After {RetryAfter}")]
    private partial void LogRateLimited(string symbol, TimeSpan? retryAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub quote for {Symbol} failed with HTTP {StatusCode}")]
    private partial void LogRequestFailed(string symbol, int statusCode);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Finnhub has no quote for {Symbol}")]
    private partial void LogNoQuote(string symbol);
}
