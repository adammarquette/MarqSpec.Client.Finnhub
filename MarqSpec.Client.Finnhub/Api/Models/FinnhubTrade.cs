namespace MarqSpec.Client.Finnhub.Api.Models;

/// <summary>One trade print from Finnhub's websocket feed.</summary>
/// <param name="Symbol">The Finnhub symbol (e.g. <c>SPY</c>, <c>BINANCE:BTCUSDT</c>).</param>
/// <param name="Price">The trade price. <see cref="decimal"/>, never a float — a price is money.</param>
/// <param name="Volume">The trade size.</param>
/// <param name="TimestampUtc">When the trade occurred, from Finnhub's millisecond epoch.</param>
/// <param name="Conditions">
/// The trade-condition codes Finnhub attached (<c>c</c>), in the order it sent them; empty when it sent none. The
/// codes are the venue's, passed through as text: what each means, and whether a print counts toward a bar or a
/// last price, is the consumer's to decide.
/// </param>
/// <remarks>
/// Equality compares <see cref="Conditions"/> by content, in order, so two identical prints are equal as they were
/// before the codes were carried.
/// </remarks>
public sealed record FinnhubTrade(
    string Symbol,
    decimal Price,
    decimal Volume,
    DateTimeOffset TimestampUtc,
    IReadOnlyList<string> Conditions)
{
    /// <summary>Creates a trade with no condition codes.</summary>
    /// <param name="symbol">The Finnhub symbol.</param>
    /// <param name="price">The trade price.</param>
    /// <param name="volume">The trade size.</param>
    /// <param name="timestampUtc">When the trade occurred.</param>
    public FinnhubTrade(string symbol, decimal price, decimal volume, DateTimeOffset timestampUtc)
        : this(symbol, price, volume, timestampUtc, [])
    {
    }

    /// <inheritdoc />
    public bool Equals(FinnhubTrade? other) =>
        other is not null
        && Symbol == other.Symbol
        && Price == other.Price
        && Volume == other.Volume
        && TimestampUtc == other.TimestampUtc
        && (Conditions ?? []).SequenceEqual(other.Conditions ?? []);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Symbol);
        hash.Add(Price);
        hash.Add(Volume);
        hash.Add(TimestampUtc);
        foreach (string condition in Conditions ?? [])
        {
            hash.Add(condition);
        }

        return hash.ToHashCode();
    }
}
