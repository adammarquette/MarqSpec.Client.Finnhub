namespace MarqSpec.Client.Finnhub.WebSocket;

/// <summary>An error frame Finnhub sent on the trade stream, raised by <c>IFinnhubQuoteStream.ErrorReceived</c>.</summary>
/// <remarks>
/// Finnhub reports problems such as too many subscriptions in-band, as <c>{"type":"error","msg":…}</c>. The stream keeps
/// reading after one: what to do about it is the consumer's call.
/// </remarks>
public sealed class FinnhubStreamErrorEventArgs : EventArgs
{
    /// <summary>Creates the event data.</summary>
    /// <param name="message">Finnhub's message, with the API token redacted.</param>
    public FinnhubStreamErrorEventArgs(string message)
    {
        Message = message;
    }

    /// <summary>Finnhub's message, with the API token redacted. Empty when the frame carried none.</summary>
    public string Message { get; }
}
