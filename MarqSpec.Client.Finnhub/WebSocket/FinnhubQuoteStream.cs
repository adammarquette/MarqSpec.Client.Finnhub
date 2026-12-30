using System.Text.Json;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.WebSocket;

/// <summary>The Finnhub websocket trade feed.</summary>
public interface IFinnhubQuoteStream : IDisposable, IAsyncDisposable
{
    /// <summary>The symbols currently subscribed.</summary>
    IReadOnlyCollection<string> Subscribed { get; }

    /// <summary>Where the connection stands now.</summary>
    FinnhubConnectionStatus ConnectionStatus { get; }

    /// <summary>
    /// Raised on every connection transition: connecting, connected, reconnecting (with the backoff and the reason),
    /// disconnected. Raised on the reader's loop; keep handlers short. A handler that throws is logged and ignored.
    /// </summary>
    event EventHandler<FinnhubConnectionStatusChangedEventArgs>? ConnectionStatusChanged;

    /// <summary>
    /// Raised when Finnhub sends an error frame. The stream keeps reading. Raised on the reader's loop; a handler that
    /// throws is logged and ignored.
    /// </summary>
    event EventHandler<FinnhubStreamErrorEventArgs>? ErrorReceived;

    /// <summary>Subscribes to a symbol's trades.</summary>
    /// <param name="symbol">The Finnhub symbol.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="FinnhubSubscriptionLimitException">The free-tier symbol cap would be exceeded.</exception>
    Task SubscribeAsync(string symbol, CancellationToken cancellationToken);

    /// <summary>Unsubscribes from a symbol.</summary>
    /// <param name="symbol">The Finnhub symbol.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task UnsubscribeAsync(string symbol, CancellationToken cancellationToken);

    /// <summary>
    /// Reads trades until the token is cancelled, reconnecting with backoff and re-subscribing across drops and failed
    /// connects. When the reader stops, the connection is closed gracefully.
    /// </summary>
    /// <param name="cancellationToken">Stops the stream.</param>
    /// <returns>Trades as they arrive.</returns>
    IAsyncEnumerable<FinnhubTrade> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Streams Finnhub trades over a websocket, holding the subscription set so it survives a reconnect.
/// </summary>
/// <remarks>
/// <para>
/// <b>The cap is enforced here, at the call.</b> Finnhub's free tier allows a bounded number of simultaneous
/// symbol subscriptions and simply ignores the excess — so an over-cap subscribe would "succeed" and the symbol
/// would just never produce a tick, discovered later by its absence. Refusing the call turns a silent gap into a
/// loud, immediate failure naming the cap.
/// </para>
/// <para>
/// <b>The subscription set is the client's, not the socket's.</b> A dropped connection loses the server's view of
/// what we wanted; keeping it locally is what lets a reconnect restore it. A reconnect that comes back subscribed
/// to nothing looks perfectly healthy from the outside and delivers no data.
/// </para>
/// <para>
/// <b>Reconnecting is transport, not policy</b> (ADR-0006). A drop, a failed connect, a failed re-subscribe or a
/// failed receive all lead to the same place: wait out an exponential backoff
/// (<see cref="WebSocketOptions"/>), reconnect, re-subscribe. Only the reader's cancellation ends the stream;
/// <see cref="ConnectionStatusChanged"/> tells the consumer what is happening so it can decide to stop.
/// </para>
/// <para>
/// <b>One socket at a time, behind one gate.</b> The reconnect swaps the socket while holding the gate, and every
/// send takes the same gate, so a subscribe never lands on a socket being torn down.
/// </para>
/// <para>
/// <b>One reader at a time.</b> <see cref="ReadAsync"/> owns the connection while it runs and closes it when it
/// stops; <c>AddFinnhubClient</c> registers the stream as a singleton so a host holds one connection, and the host
/// fans trades out itself.
/// </para>
/// </remarks>
public sealed partial class FinnhubQuoteStream : IFinnhubQuoteStream
{
    private const string Redacted = "[redacted]";

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Func<IFinnhubWebSocket> _socketFactory;
    private readonly FinnhubOptions _options;

    // A copy of the reconnect and close settings validated in the constructor. The options object is live, so a
    // later edit to it, even an invalid one, could otherwise reach a reconnect and end the read (gh#62).
    private readonly WebSocketOptions _socketOptions;
    private readonly ILogger<FinnhubQuoteStream> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly HashSet<string> _subscribed = new(StringComparer.OrdinalIgnoreCase);

    // Guards _socket: the reconnect's swap, every send, and the close. Never held while an event is raised, so a
    // handler may call SubscribeAsync without deadlocking. Deliberately not disposed: a reader finishing after
    // Dispose still needs it to close cleanly, and SemaphoreSlim holds nothing unmanaged unless its wait handle is used.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Cancelled by Dispose/DisposeAsync so a reader sleeping in backoff, connecting or receiving wakes and ends
    // instead of waiting out the delay. Not disposed, for the same reason as the gate: holds nothing unmanaged.
    private readonly CancellationTokenSource _disposeCts = new();

    private IFinnhubWebSocket? _socket;
    private volatile FinnhubConnectionStatus _status = FinnhubConnectionStatus.Disconnected;
    private volatile bool _disposed;

    /// <summary>Creates the stream.</summary>
    /// <param name="socketFactory">Builds a fresh transport — called again on every reconnect.</param>
    /// <param name="options">Finnhub configuration, including the token, the symbol cap and the reconnect settings.</param>
    /// <param name="logger">The logger. Never handed the token or the connect URI, which carries it.</param>
    /// <param name="timeProvider">The clock the backoff and close timeout run on. Defaults to the system clock.</param>
    /// <exception cref="InvalidOperationException">
    /// The configuration is invalid, e.g. no API token, and the options were built by hand.
    /// </exception>
    /// <exception cref="OptionsValidationException">
    /// The configuration is invalid and the options came from <c>AddFinnhubClient</c>: its validator runs when
    /// <c>options.Value</c> is read, before this constructor's own check (and at host start).
    /// </exception>
    public FinnhubQuoteStream(
        Func<IFinnhubWebSocket> socketFactory,
        IOptions<FinnhubOptions> options,
        ILogger<FinnhubQuoteStream> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(socketFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _socketFactory = socketFactory;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _options.Validate();
        WebSocketOptions socket = _options.WebSocketOptions;
        _socketOptions = new WebSocketOptions
        {
            InitialReconnectDelay = socket.InitialReconnectDelay,
            MaxReconnectDelay = socket.MaxReconnectDelay,
            CloseTimeout = socket.CloseTimeout,
            MaxMessageSize = socket.MaxMessageSize,
        };
    }

    /// <inheritdoc />
    public event EventHandler<FinnhubConnectionStatusChangedEventArgs>? ConnectionStatusChanged;

    /// <summary>The clock the backoff and close timeout run on, for the registration tests.</summary>
    internal TimeProvider TimeProvider => _timeProvider;

    /// <summary>What builds each connection's transport, for the registration tests.</summary>
    internal Func<IFinnhubWebSocket> SocketFactory => _socketFactory;

    /// <inheritdoc />
    public event EventHandler<FinnhubStreamErrorEventArgs>? ErrorReceived;

    /// <inheritdoc />
    public IReadOnlyCollection<string> Subscribed
    {
        get
        {
            lock (_subscribed)
            {
                return [.. _subscribed];
            }
        }
    }

    /// <inheritdoc />
    public FinnhubConnectionStatus ConnectionStatus => _status;

    /// <inheritdoc />
    public async Task SubscribeAsync(string symbol, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);

        lock (_subscribed)
        {
            // Already subscribed is a no-op, not a cap consumer -- otherwise a caller re-subscribing on its own
            // reconnect logic would spend cap it already holds.
            if (!_subscribed.Contains(symbol) && _subscribed.Count >= _options.MaxSubscribedSymbols)
            {
                throw new FinnhubSubscriptionLimitException(_options.MaxSubscribedSymbols, symbol);
            }

            _subscribed.Add(symbol);
        }

        // The set is updated first, outside the gate, so the cap answers at once. If a reconnect holds the gate,
        // its re-subscribe may already carry this symbol; the send below then repeats it, which Finnhub tolerates.
        await SendIfConnectedAsync(Frame("subscribe", symbol), cancellationToken);
    }

    /// <inheritdoc />
    public async Task UnsubscribeAsync(string symbol, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);

        lock (_subscribed)
        {
            _subscribed.Remove(symbol);
        }

        await SendIfConnectedAsync(Frame("unsubscribe", symbol), cancellationToken);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<FinnhubTrade> ReadAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        int failures = 0;
        string? reason = null;
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        CancellationToken token = linked.Token;
        try
        {
            while (!token.IsCancellationRequested && !_disposed)
            {
                if (failures > 0)
                {
                    TimeSpan delay = ReconnectDelay(failures);
                    SetStatus(FinnhubConnectionStatus.Reconnecting, failures, delay, reason);
                    LogReconnecting(failures, delay.TotalMilliseconds);
                    try
                    {
                        await Task.Delay(delay, _timeProvider, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        yield break;
                    }
                }

                SetStatus(FinnhubConnectionStatus.Connecting, failures);
                (IFinnhubWebSocket? socket, string? connectFailure) connection;
                try
                {
                    connection = await OpenAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    yield break;
                }

                if (connection.socket is not { } socket)
                {
                    failures++;
                    reason = connection.connectFailure;
                    continue;
                }

                SetStatus(FinnhubConnectionStatus.Connected, failures);

                while (!token.IsCancellationRequested && !_disposed)
                {
                    string? frame;
                    try
                    {
                        frame = await socket.ReceiveAsync(token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        yield break;
                    }
                    catch (Exception exception)
                    {
                        // Any transport fault mid-read is a drop: the reconnect below repairs it. Ending the
                        // enumeration here would contradict the "reconnecting across drops" contract.
                        reason = Describe(exception);
                        LogReceiveFailed(reason);
                        break;
                    }

                    // A null frame is a closed socket. Break to the outer loop, which reconnects AND re-subscribes --
                    // the whole reason the subscription set lives on this object.
                    if (frame is null)
                    {
                        reason = "The server closed the connection.";
                        LogSocketClosed();
                        break;
                    }

                    FinnhubStreamEnvelope? envelope = ParseFrame(frame);

                    // Only a trade or a keep-alive proves the connection works, so only those restart the backoff.
                    // An error frame followed by a close (e.g. a rejected token) must keep backing off.
                    if (envelope?.Type is "trade" or "ping")
                    {
                        failures = 0;
                    }

                    foreach (FinnhubTrade trade in HandleFrame(envelope))
                    {
                        yield return trade;
                    }
                }

                failures++;
            }
        }
        finally
        {
            // The reader is the connection's owner: when it stops, the connection closes, with a close frame.
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                await ReleaseSocketAsync();
            }
            finally
            {
                _gate.Release();
            }

            SetStatus(FinnhubConnectionStatus.Disconnected, 0);
        }
    }

    /// <summary>Closes the connection gracefully, then releases it. Prefer this over <see cref="Dispose"/>.</summary>
    /// <returns>A task that completes once the connection is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            await ReleaseSocketAsync();
        }
        finally
        {
            _gate.Release();
        }

        SetStatus(FinnhubConnectionStatus.Disconnected, 0);
    }

    /// <summary>Releases the connection without a close frame. Use <see cref="DisposeAsync"/> to close gracefully.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        Interlocked.Exchange(ref _socket, null)?.Dispose();
    }

    private static string Frame(string type, string symbol) =>
        JsonSerializer.Serialize(new { type, symbol }, _jsonOptions);

    private FinnhubStreamEnvelope? ParseFrame(string frame)
    {
        try
        {
            FinnhubStreamEnvelope? envelope = JsonSerializer.Deserialize<FinnhubStreamEnvelope>(frame, _jsonOptions);
            if (envelope is null)
            {
                LogUnknownFrame("(none)");
            }

            return envelope;
        }
        catch (JsonException)
        {
            // A frame we cannot read is not a reason to tear down a working stream. Its content is not logged: it
            // is untrusted wire data.
            LogMalformedFrame(frame.Length);
            return null;
        }
    }

    private IEnumerable<FinnhubTrade> HandleFrame(FinnhubStreamEnvelope? envelope)
    {
        if (envelope is null)
        {
            yield break;
        }

        switch (envelope.Type)
        {
            case "trade":
                foreach (FinnhubTrade trade in ToTrades(envelope.Data))
                {
                    yield return trade;
                }

                break;
            case "ping":
                // Finnhub's keep-alive. Nothing to do.
                break;
            case "error":
                RaiseError(Redact(envelope.Msg ?? string.Empty));
                break;
            default:
                LogUnknownFrame(envelope.Type ?? "(none)");
                break;
        }
    }

    private static IEnumerable<FinnhubTrade> ToTrades(IReadOnlyList<FinnhubTradePayload>? data)
    {
        if (data is null)
        {
            yield break;
        }

        foreach (FinnhubTradePayload payload in data)
        {
            if (string.IsNullOrWhiteSpace(payload.S))
            {
                continue;
            }

            yield return new FinnhubTrade(
                payload.S,
                payload.P,
                payload.V,
                DateTimeOffset.FromUnixTimeMilliseconds(payload.T),
                ToConditions(payload.C));
        }
    }

    // Finnhub documents `c` as a list of trade-condition codes, sent as strings. It is read loosely on purpose: a
    // code that arrives as a number is kept as its text, and anything else is skipped, because failing the frame
    // would drop the print's price along with its annotation.
    private static IReadOnlyList<string> ToConditions(JsonElement? codes)
    {
        if (codes is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() == 0)
        {
            return [];
        }

        List<string> conditions = new(array.GetArrayLength());
        foreach (JsonElement code in array.EnumerateArray())
        {
            switch (code.ValueKind)
            {
                case JsonValueKind.String when code.GetString() is { Length: > 0 } text:
                    conditions.Add(text);
                    break;
                case JsonValueKind.Number:
                    conditions.Add(code.GetRawText());
                    break;
            }
        }

        return conditions;
    }

    /// <summary>Swaps in a fresh, connected, re-subscribed socket — or reports why it could not.</summary>
    private async Task<(IFinnhubWebSocket? Socket, string? Failure)> OpenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await ReleaseSocketAsync();

            IFinnhubWebSocket socket = _socketFactory();
            _socket = socket;
            try
            {
                // The connect URI carries the token (Finnhub's handshake, R-8). It is never logged.
                Uri endpoint = new($"{_options.WebsocketUrl}?token={Uri.EscapeDataString(_options.ApiKey)}");
                await socket.ConnectAsync(endpoint, cancellationToken);

                // THE reconnect obligation. The server knows nothing about what we wanted before the drop.
                string[] symbols;
                lock (_subscribed)
                {
                    symbols = [.. _subscribed];
                }

                foreach (string symbol in symbols)
                {
                    await socket.SendAsync(Frame("subscribe", symbol), cancellationToken);
                }

                LogConnected(symbols.Length);
                return (socket, null);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                string failure = Describe(exception);
                LogConnectFailed(failure);
                return (null, failure);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends a frame if a connection is open. Callers outside the reader go through the gate.</summary>
    private async Task SendIfConnectedAsync(string frame, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_socket is not { IsOpen: true } socket)
            {
                // Not connected: the next connect replays the whole set.
                return;
            }

            try
            {
                await socket.SendAsync(frame, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The socket is going away. The reader sees the drop and its reconnect replays the set, which
                // already reflects this call -- so the caller is not handed a transport fault for it.
                LogSendFailed(Describe(exception));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Closes (bounded by the close timeout) and disposes the current socket. Call with the gate held.</summary>
    private async Task ReleaseSocketAsync()
    {
        IFinnhubWebSocket? socket = Interlocked.Exchange(ref _socket, null);
        if (socket is null)
        {
            return;
        }

        try
        {
            using CancellationTokenSource timeout = new(_socketOptions.CloseTimeout, _timeProvider);
            await socket.CloseAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            // A close that times out or fails still ends in a released socket; nothing to propagate.
            LogCloseFailed(Describe(exception));
        }
        finally
        {
            socket.Dispose();
        }
    }

    private TimeSpan ReconnectDelay(int failures)
    {
        // Doubling from the initial delay, capped. The exponent is bounded so the multiplication cannot overflow.
        double factor = Math.Pow(2, Math.Min(failures - 1, 30));
        double ticks = Math.Min(_socketOptions.InitialReconnectDelay.Ticks * factor, _socketOptions.MaxReconnectDelay.Ticks);
        return TimeSpan.FromTicks((long)ticks);
    }

    private void SetStatus(
        FinnhubConnectionStatus status, int consecutiveFailures, TimeSpan? retryDelay = null, string? reason = null)
    {
        FinnhubConnectionStatus previous = _status;
        _status = status;

        // Reconnecting and Connecting repeat across attempts and are worth reporting each time; a repeated
        // Disconnected or Connected carries nothing new.
        if (previous == status && status is FinnhubConnectionStatus.Disconnected or FinnhubConnectionStatus.Connected)
        {
            return;
        }

        try
        {
            ConnectionStatusChanged?.Invoke(
                this,
                new FinnhubConnectionStatusChangedEventArgs(previous, status, consecutiveFailures, retryDelay, reason));
        }
        catch (Exception exception)
        {
            LogHandlerFailed(nameof(ConnectionStatusChanged), exception);
        }
    }

    private void RaiseError(string message)
    {
        LogErrorFrame(message);
        try
        {
            ErrorReceived?.Invoke(this, new FinnhubStreamErrorEventArgs(message));
        }
        catch (Exception exception)
        {
            LogHandlerFailed(nameof(ErrorReceived), exception);
        }
    }

    /// <summary>The exception's type and message, token redacted. Exceptions are never logged whole: a message
    /// that echoes the connect URI would carry the token.</summary>
    private string Describe(Exception exception) => $"{exception.GetType().Name}: {Redact(exception.Message)}";

    private string Redact(string text)
    {
        if (string.IsNullOrEmpty(_options.ApiKey))
        {
            return text;
        }

        return text
            .Replace(Uri.EscapeDataString(_options.ApiKey), Redacted, StringComparison.Ordinal)
            .Replace(_options.ApiKey, Redacted, StringComparison.Ordinal);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Finnhub trade stream connected; subscribed {SymbolCount} symbols")]
    private partial void LogConnected(int symbolCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finnhub trade stream closed by the server; reconnecting")]
    private partial void LogSocketClosed();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub trade stream could not connect: {Reason}")]
    private partial void LogConnectFailed(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub trade stream receive failed: {Reason}")]
    private partial void LogReceiveFailed(string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Finnhub trade stream reconnecting after {ConsecutiveFailures} failure(s) in {DelayMs} ms")]
    private partial void LogReconnecting(int consecutiveFailures, double delayMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Finnhub trade stream error frame: {ErrorMessage}")]
    private partial void LogErrorFrame(string errorMessage);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Finnhub trade stream skipped an unreadable frame ({Length} chars)")]
    private partial void LogMalformedFrame(int length);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Finnhub trade stream skipped a frame of type {FrameType}")]
    private partial void LogUnknownFrame(string frameType);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Finnhub trade stream send failed on a dropping socket: {Reason}")]
    private partial void LogSendFailed(string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Finnhub trade stream close did not complete cleanly: {Reason}")]
    private partial void LogCloseFailed(string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "A {EventName} handler threw; the stream carries on")]
    private partial void LogHandlerFailed(string eventName, Exception exception);

    private sealed record FinnhubStreamEnvelope(string? Type, IReadOnlyList<FinnhubTradePayload>? Data, string? Msg);

    // Finnhub's wire shape: single-letter fields. Kept internal so the abbreviations never leave this file.
    private sealed record FinnhubTradePayload(string? S, decimal P, decimal V, long T, JsonElement? C);
}
