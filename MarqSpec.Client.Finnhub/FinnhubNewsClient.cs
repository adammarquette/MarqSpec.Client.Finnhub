using System.Globalization;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Api.Rest;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub;

/// <summary>
/// A typed, async client for Finnhub's news REST API: market news by category, and company news by symbol and date
/// range. Data-only: it fetches news and nothing else. Errors are the
/// caller's to handle — a failure surfaces as <see cref="FinnhubApiException"/> rather than being swallowed, so a
/// consumer can degrade to another source.
/// </summary>
/// <remarks>
/// <para>
/// <b>A rate limit is a distinct outcome.</b> HTTP 429 surfaces as <see cref="FinnhubRateLimitException"/>, as it
/// does for quotes; any other failure as <see cref="FinnhubApiException"/> with its status, or with none when no
/// answer arrived. Registered through <c>AddFinnhubClient</c>, transient failures are retried first (ADR-0005).
/// </para>
/// <para>
/// The API token authenticates via the <c>X-Finnhub-Token</c> header, never a query-string parameter — a token in
/// a URL leaks into logs and proxies.
/// </para>
/// </remarks>
public sealed partial class FinnhubNewsClient : IFinnhubNewsClient
{
    private readonly IFinnhubRestApi _api;
    private readonly FinnhubOptions _options;
    private readonly ILogger<FinnhubNewsClient> _logger;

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
    public FinnhubNewsClient(HttpClient httpClient, IOptions<FinnhubOptions> options, ILogger<FinnhubNewsClient> logger)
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
    public Task<IReadOnlyList<FinnhubNewsArticle>> GetMarketNewsAsync(string category, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);

        return GetMarketNewsCoreAsync(category, minId: null, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FinnhubNewsArticle>> GetMarketNewsAsync(
        string category, long minId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentOutOfRangeException.ThrowIfNegative(minId);

        return GetMarketNewsCoreAsync(category, minId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FinnhubNewsArticle>> GetCompanyNewsAsync(
        string symbol, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        if (to < from)
        {
            throw new ArgumentException($"The range ends ({to:O}) before it starts ({from:O}).", nameof(to));
        }

        // Finnhub documents YYYY-MM-DD. The invariant culture keeps a caller's calendar (Hijri, Thai Buddhist, …)
        // and digit set off the wire.
        string fromText = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string toText = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string description = $"Finnhub company news for '{symbol}' from {fromText} to {toText}";

        LogRequestingCompanyNews(symbol, fromText, toText);
        using Refit.IApiResponse<List<FinnhubNewsArticle>?> response = await FinnhubRest.SendAsync(
            () => _api.GetCompanyNewsAsync(symbol, fromText, toText, _options.ApiKey, cancellationToken),
            description,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            LogCompanyNewsFailed(symbol, FinnhubRest.Status(response));
        }

        FinnhubRest.ThrowIfFailed(response, description);

        return response.Content ?? [];
    }

    private async Task<IReadOnlyList<FinnhubNewsArticle>> GetMarketNewsCoreAsync(
        string category, long? minId, CancellationToken cancellationToken)
    {
        string description = $"Finnhub market news for category '{category}'";

        LogRequesting(category);
        using Refit.IApiResponse<List<FinnhubNewsArticle>?> response = await FinnhubRest.SendAsync(
            () => _api.GetMarketNewsAsync(category, minId, _options.ApiKey, cancellationToken), description, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            LogRequestFailed(category, FinnhubRest.Status(response));
        }

        FinnhubRest.ThrowIfFailed(response, description);

        return response.Content ?? [];
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Requesting Finnhub market news for category {Category}")]
    private partial void LogRequesting(string category);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub market news for category {Category} failed with HTTP {StatusCode}")]
    private partial void LogRequestFailed(string category, int statusCode);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Requesting Finnhub company news for {Symbol} from {From} to {To}")]
    private partial void LogRequestingCompanyNews(string symbol, string from, string to);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub company news for {Symbol} failed with HTTP {StatusCode}")]
    private partial void LogCompanyNewsFailed(string symbol, int statusCode);
}
