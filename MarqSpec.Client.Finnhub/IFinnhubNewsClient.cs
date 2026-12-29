using MarqSpec.Client.Finnhub.Api.Models;

namespace MarqSpec.Client.Finnhub;

/// <summary>The Finnhub news REST surface.</summary>
public interface IFinnhubNewsClient
{
    /// <summary>Fetches the latest market news for a category (e.g. <c>general</c>).</summary>
    /// <param name="category">The Finnhub news category: <c>general</c>, <c>forex</c>, <c>crypto</c> or <c>merger</c>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The articles Finnhub returned, newest first.</returns>
    Task<IReadOnlyList<FinnhubNewsArticle>> GetMarketNewsAsync(string category, CancellationToken cancellationToken);

    /// <summary>
    /// Fetches the market news for a category published after an article the caller already holds, so a poller
    /// fetches only what is new (Finnhub's <c>minId</c>).
    /// </summary>
    /// <param name="category">The Finnhub news category: <c>general</c>, <c>forex</c>, <c>crypto</c> or <c>merger</c>.</param>
    /// <param name="minId">
    /// Only articles with an <see cref="FinnhubNewsArticle.Id"/> greater than this are returned. Pass the highest id
    /// already seen. Zero means no lower bound.
    /// </param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The newer articles Finnhub returned, newest first; empty when there are none.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minId"/> is negative.</exception>
    Task<IReadOnlyList<FinnhubNewsArticle>> GetMarketNewsAsync(
        string category, long minId, CancellationToken cancellationToken);

    /// <summary>Fetches the news Finnhub holds for one symbol over a date range (R-2).</summary>
    /// <param name="symbol">The company symbol (e.g. <c>AAPL</c>).</param>
    /// <param name="from">The first day of the range, inclusive.</param>
    /// <param name="to">The last day of the range, inclusive. May equal <paramref name="from"/>.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The articles Finnhub returned; empty when it has none for the symbol in the range.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="symbol"/> is blank, or <paramref name="to"/> is before <paramref name="from"/>.
    /// </exception>
    /// <remarks>
    /// Finnhub reads the dates as calendar days in its own reckoning; the client sends them as <c>yyyy-MM-dd</c> and
    /// does not convert them from any time zone. How far back a key may look is Finnhub's plan limit, not this
    /// client's.
    /// </remarks>
    Task<IReadOnlyList<FinnhubNewsArticle>> GetCompanyNewsAsync(
        string symbol, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}
