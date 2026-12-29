using System.Globalization;
using MarqSpec.Client.Finnhub.FakeServer.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace MarqSpec.Client.Finnhub.FakeServer.Endpoints;

/// <summary>The REST endpoints the client calls, at Finnhub's paths under <c>/api/v1</c>.</summary>
public static class RestEndpoints
{
    /// <summary>Maps <c>GET /api/v1/news</c>, <c>GET /api/v1/company-news</c> and <c>GET /api/v1/quote</c>.</summary>
    public static IEndpointRouteBuilder MapRestEndpoints(this IEndpointRouteBuilder app)
    {
        // Finnhub answers an unknown category with an empty list. minId keeps only the articles after that id
        // ("Use this field to get only news after this ID", Finnhub's API reference).
        app.MapGet("/api/v1/news", (string? category, long? minId) =>
            Results.Json(
                category is not null && FakeFinnhubState.News.TryGetValue(category, out var articles)
                    ? articles.Where(a => a.Id > (minId ?? 0)).ToList()
                    : []));

        // Per-symbol news inside an inclusive YYYY-MM-DD range, compared on the article's UTC publication date. A
        // request missing a parameter, or with a date in another format, is refused: that refusal is the fake's own
        // (Finnhub documents all three as required), and it is what makes a mis-formatted date fail a test.
        app.MapGet("/api/v1/company-news", (string? symbol, string? from, string? to) =>
        {
            if (symbol is null
                || !DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly start)
                || !DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly end))
            {
                return Results.Json(new { error = "Wrong format for symbol, from or to." }, statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            if (!FakeFinnhubState.CompanyNews.TryGetValue(symbol, out var articles))
            {
                return Results.Json(Array.Empty<object>());
            }

            return Results.Json(articles.Where(a =>
            {
                DateOnly published = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(a.Datetime).UtcDateTime);
                return published >= start && published <= end;
            }).ToList());
        });

        // Finnhub answers an unknown symbol with HTTP 200 and all zeros, not a 404.
        app.MapGet("/api/v1/quote", (string? symbol) =>
        {
            if (symbol is null || !FakeFinnhubState.Quotes.TryGetValue(symbol, out QuoteSeed? quote))
            {
                return Results.Json(new { c = 0m, d = (decimal?)null, dp = (decimal?)null, h = 0m, l = 0m, o = 0m, pc = 0m, t = 0L });
            }

            return Results.Json(new
            {
                c = quote.Current,
                d = quote.Change,
                dp = quote.PercentChange,
                h = quote.High,
                l = quote.Low,
                o = quote.Open,
                pc = quote.PreviousClose,
                t = quote.Timestamp,
            });
        });

        return app;
    }
}
