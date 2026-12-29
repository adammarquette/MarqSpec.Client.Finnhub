using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Exceptions;

namespace MarqSpec.Client.Finnhub;

/// <summary>The Finnhub market-data REST surface — the snapshot the websocket cannot give you.</summary>
public interface IFinnhubMarketDataClient
{
    /// <summary>Fetches the current quote snapshot for a symbol.</summary>
    /// <param name="symbol">The Finnhub symbol.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>
    /// The snapshot, or <see langword="null"/> when Finnhub has no quote for the symbol: it answers an unknown symbol
    /// (or one with nothing to report yet) with HTTP 200, zero prices and no timestamp, which is no quote, not a
    /// price of zero.
    /// </returns>
    /// <exception cref="FinnhubRateLimitException">The free-tier rate limit was exceeded.</exception>
    /// <exception cref="FinnhubApiException">Finnhub refused the request, failed, or no answer arrived.</exception>
    Task<FinnhubQuote?> GetQuoteAsync(string symbol, CancellationToken cancellationToken);
}
