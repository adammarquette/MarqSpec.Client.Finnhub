namespace MarqSpec.Client.Finnhub.WebSocket;

/// <summary>A change in the trade stream's connection, raised by <c>IFinnhubQuoteStream.ConnectionStatusChanged</c>.</summary>
public sealed class FinnhubConnectionStatusChangedEventArgs : EventArgs
{
    /// <summary>Creates the event data.</summary>
    /// <param name="previousStatus">The status before the change.</param>
    /// <param name="status">The status now.</param>
    /// <param name="consecutiveFailures">Connection failures since the last connection that delivered a frame.</param>
    /// <param name="retryDelay">The wait before the next attempt, when <paramref name="status"/> is reconnecting.</param>
    /// <param name="reason">Why the connection dropped or failed, with the API token redacted.</param>
    public FinnhubConnectionStatusChangedEventArgs(
        FinnhubConnectionStatus previousStatus,
        FinnhubConnectionStatus status,
        int consecutiveFailures,
        TimeSpan? retryDelay,
        string? reason)
    {
        PreviousStatus = previousStatus;
        Status = status;
        ConsecutiveFailures = consecutiveFailures;
        RetryDelay = retryDelay;
        Reason = reason;
    }

    /// <summary>The status before the change.</summary>
    public FinnhubConnectionStatus PreviousStatus { get; }

    /// <summary>The status now.</summary>
    public FinnhubConnectionStatus Status { get; }

    /// <summary>
    /// Connection failures since the last connection that delivered a frame. Zero on a healthy connection; a consumer
    /// that wants to give up after N failures cancels its reader when this reaches N.
    /// </summary>
    public int ConsecutiveFailures { get; }

    /// <summary>The wait before the next attempt. Set only for <see cref="FinnhubConnectionStatus.Reconnecting"/>.</summary>
    public TimeSpan? RetryDelay { get; }

    /// <summary>
    /// Why the connection dropped or failed — the exception type and message, or that the server closed it. The API
    /// token is redacted. Set only for <see cref="FinnhubConnectionStatus.Reconnecting"/>.
    /// </summary>
    public string? Reason { get; }
}
