namespace MarqSpec.Client.Finnhub.Api.Models;

/// <summary>A point-in-time quote snapshot, from Finnhub's <c>/quote</c>.</summary>
/// <param name="Symbol">The Finnhub symbol.</param>
/// <param name="Current">The current price (<c>c</c>).</param>
/// <param name="Change">
/// The change from the previous close (<c>d</c>), signed. Null when Finnhub sends none.
/// </param>
/// <param name="PercentChange">
/// The change from the previous close as a percentage (<c>dp</c>): <c>0.52</c> means 0.52 %, not 52 %. Null when
/// Finnhub sends none.
/// </param>
/// <param name="High">The session high (<c>h</c>).</param>
/// <param name="Low">The session low (<c>l</c>).</param>
/// <param name="Open">The session open (<c>o</c>).</param>
/// <param name="PreviousClose">The previous session's close (<c>pc</c>).</param>
/// <param name="TimestampUtc">When Finnhub computed the snapshot (<c>t</c>, epoch seconds).</param>
public sealed record FinnhubQuote(
    string Symbol,
    decimal Current,
    decimal? Change,
    decimal? PercentChange,
    decimal High,
    decimal Low,
    decimal Open,
    decimal PreviousClose,
    DateTimeOffset TimestampUtc);
