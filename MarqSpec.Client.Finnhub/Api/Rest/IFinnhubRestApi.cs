using MarqSpec.Client.Finnhub.Api.Models;
using Refit;

namespace MarqSpec.Client.Finnhub.Api.Rest;

/// <summary>
/// The Finnhub REST endpoints this library calls, declared for Refit (ADR-0004). Internal: the public surface is
/// <see cref="IFinnhubNewsClient"/> and <see cref="IFinnhubMarketDataClient"/>, which turn these raw responses into
/// models or typed errors.
/// </summary>
/// <remarks>
/// Each method returns <see cref="IApiResponse{T}"/> rather than <c>T</c> so a non-success status comes back as data
/// the client inspects (status, <c>Retry-After</c>) instead of Refit's own exception type. The token is a header
/// parameter on every call: it is never put in a REST URL (R-8).
/// </remarks>
internal interface IFinnhubRestApi
{
    /// <summary>
    /// <c>GET /news?category=…[&amp;minId=…]</c> — the latest market news in a category, optionally only after an
    /// article id. A null <paramref name="minId"/> is left off the URL.
    /// </summary>
    [Get("/news")]
    Task<IApiResponse<List<FinnhubNewsArticle>?>> GetMarketNewsAsync(
        [Query] string category,
        [Query] long? minId,
        [Header(FinnhubRest.TokenHeader)] string token,
        CancellationToken cancellationToken);

    /// <summary>
    /// <c>GET /company-news?symbol=…&amp;from=…&amp;to=…</c> — news for one symbol in an inclusive date range. The
    /// dates are already <c>yyyy-MM-dd</c> strings: formatting is the caller's, so the culture never reaches the URL.
    /// </summary>
    [Get("/company-news")]
    Task<IApiResponse<List<FinnhubNewsArticle>?>> GetCompanyNewsAsync(
        [Query] string symbol,
        [Query] string from,
        [Query] string to,
        [Header(FinnhubRest.TokenHeader)] string token,
        CancellationToken cancellationToken);

    /// <summary><c>GET /quote?symbol=…</c> — the current quote snapshot for a symbol.</summary>
    [Get("/quote")]
    Task<IApiResponse<FinnhubQuotePayload?>> GetQuoteAsync(
        [Query] string symbol,
        [Header(FinnhubRest.TokenHeader)] string token,
        CancellationToken cancellationToken);
}

/// <summary>
/// Finnhub's <c>/quote</c> wire shape: single-letter fields. Internal so the abbreviations never reach a consumer,
/// who gets <see cref="FinnhubQuote"/>. <c>d</c> and <c>dp</c> are nullable because Finnhub sends them as null when
/// it has no quote for the symbol.
/// </summary>
internal sealed record FinnhubQuotePayload(
    decimal C, decimal? D, decimal? Dp, decimal H, decimal L, decimal O, decimal Pc, long T);
