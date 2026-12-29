namespace MarqSpec.Client.Finnhub.Configuration;

/// <summary>
/// How the trade stream reconnects and closes. Bound from <c>Finnhub:WebSocketOptions</c>; every value has a working
/// default, so a host only sets what it wants to change.
/// </summary>
/// <remarks>
/// A dropped connection is retried after <see cref="InitialReconnectDelay"/>, doubling on each consecutive failure up
/// to <see cref="MaxReconnectDelay"/>. The delay resets once a connection delivers a frame. There is no attempt
/// limit: the stream keeps trying until its reader cancels, and reports each attempt through
/// <c>IFinnhubQuoteStream.ConnectionStatusChanged</c> so the consumer can decide when to give up.
/// </remarks>
public sealed class WebSocketOptions
{
    /// <summary>The wait before the first reconnect after a drop. Must be positive; defaults to one second.</summary>
    public TimeSpan InitialReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest wait between reconnects. Must be at least <see cref="InitialReconnectDelay"/>; defaults to
    /// thirty seconds.
    /// </summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a graceful close waits for the server to acknowledge before the socket is dropped. Must be positive;
    /// defaults to five seconds.
    /// </summary>
    public TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(5);
}
