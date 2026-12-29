namespace MarqSpec.Client.Finnhub.WebSocket;

/// <summary>Where the trade stream's connection stands.</summary>
public enum FinnhubConnectionStatus
{
    /// <summary>No connection: nobody is reading, or the stream was disposed.</summary>
    Disconnected = 0,

    /// <summary>Opening a connection and re-subscribing the symbol set.</summary>
    Connecting,

    /// <summary>Connected and subscribed; trades flow.</summary>
    Connected,

    /// <summary>The connection dropped or could not be opened; waiting out the backoff before the next attempt.</summary>
    Reconnecting,
}
