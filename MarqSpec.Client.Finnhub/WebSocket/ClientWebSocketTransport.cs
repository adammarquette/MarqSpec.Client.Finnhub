using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using MarqSpec.Client.Finnhub.Configuration;

namespace MarqSpec.Client.Finnhub.WebSocket;

/// <summary>
/// The production <see cref="IFinnhubWebSocket"/> — a thin wrapper over <see cref="ClientWebSocket"/>.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately thin: it owns framing, buffer reassembly and the close handshake, and <b>no policy</b>. Every
/// decision worth testing — the subscription cap, re-subscribing after a drop, backoff, what a malformed frame does —
/// lives in <see cref="FinnhubQuoteStream"/>, above this seam, where it can be driven without a network.
/// </para>
/// <para>
/// <b>A message is decoded once, whole.</b> A websocket message can arrive in several receive chunks, and a chunk
/// boundary can fall inside a multi-byte UTF-8 character. The bytes are gathered first and decoded at end of message,
/// so the split character survives (gh#25).
/// </para>
/// <para>
/// <b>A message has a size cap.</b> Without one, a server or proxy that never sends end of message grows the buffer
/// without limit. Past <see cref="WebSocketOptions.MaxMessageSize"/> the transport stops reading, closes with
/// <c>MessageTooBig</c> and throws a <see cref="WebSocketException"/>, which the stream treats as a drop and
/// reconnects from. The exception names the limit, never the payload (gh#33).
/// </para>
/// </remarks>
public sealed class ClientWebSocketTransport : IFinnhubWebSocket
{
    private const int ReceiveChunkSize = 8192;

    private readonly System.Net.WebSockets.WebSocket _socket;
    private readonly Func<Uri, CancellationToken, Task> _connect;
    private readonly byte[] _chunk = new byte[ReceiveChunkSize];
    private readonly ArrayBufferWriter<byte> _message = new(ReceiveChunkSize);
    private bool _disposed;

    /// <summary>
    /// Creates a transport over a new, unconnected <see cref="ClientWebSocket"/>, with the default
    /// <see cref="WebSocketOptions"/>: a 1 MiB message cap and a five-second close bound.
    /// </summary>
    public ClientWebSocketTransport()
        : this(new WebSocketOptions())
    {
    }

    /// <summary>Creates a transport over a new, unconnected <see cref="ClientWebSocket"/>.</summary>
    /// <param name="options">
    /// The settings it uses: <see cref="WebSocketOptions.MaxMessageSize"/>, the largest message to gather (a longer
    /// one closes the socket with <c>MessageTooBig</c> and makes <see cref="ReceiveAsync"/> throw), and
    /// <see cref="WebSocketOptions.CloseTimeout"/>, how long that close frame may take to send. <c>AddFinnhubClient</c>
    /// passes the configured ones; a stream built by hand should pass the same.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The message cap or the close timeout is not positive.</exception>
    public ClientWebSocketTransport(WebSocketOptions options)
        : this(CheckedMaxMessageSize(options), CheckedCloseTimeout(options))
    {
    }

    /// <summary>The seam the unit tests use: any <see cref="System.Net.WebSockets.WebSocket"/> plus how to connect it.</summary>
    internal ClientWebSocketTransport(
        System.Net.WebSockets.WebSocket socket,
        Func<Uri, CancellationToken, Task> connect,
        int maxMessageSize = WebSocketOptions.DefaultMaxMessageSize,
        TimeSpan? closeTimeout = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageSize);
        TimeSpan close = closeTimeout ?? new WebSocketOptions().CloseTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(close, TimeSpan.Zero, nameof(closeTimeout));

        _socket = socket;
        _connect = connect;
        MaxMessageSize = maxMessageSize;
        CloseTimeout = close;
    }

    private ClientWebSocketTransport(int maxMessageSize, TimeSpan closeTimeout)
        : this(new ClientWebSocket(), maxMessageSize, closeTimeout)
    {
    }

    private ClientWebSocketTransport(ClientWebSocket socket, int maxMessageSize, TimeSpan closeTimeout)
        : this(socket, socket.ConnectAsync, maxMessageSize, closeTimeout)
    {
    }

    /// <summary>The largest message, in bytes, this transport gathers.</summary>
    internal int MaxMessageSize { get; }

    /// <summary>How long the <c>MessageTooBig</c> close frame may take to send.</summary>
    internal TimeSpan CloseTimeout { get; }

    /// <summary>How many bytes of the current message are gathered, for the cap tests.</summary>
    internal int BufferedCount => _message.WrittenCount;

    /// <inheritdoc />
    public bool IsOpen => _socket.State == WebSocketState.Open;

    /// <inheritdoc />
    public Task ConnectAsync(Uri uri, CancellationToken cancellationToken) => _connect(uri, cancellationToken);

    /// <inheritdoc />
    public Task SendAsync(string text, CancellationToken cancellationToken) =>
        _socket.SendAsync(
            new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);

    /// <inheritdoc />
    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        _message.Clear();

        while (true)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await _socket.ReceiveAsync(new ArraySegment<byte>(_chunk), cancellationToken);
            }
            catch (WebSocketException)
            {
                // A dropped connection reads as "closed" to the caller, which reconnects and re-subscribes. It is
                // not an error to propagate: a feed that ends the process on a transient drop is worse than one
                // that reconnects.
                return null;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (_message.WrittenCount + result.Count > MaxMessageSize)
            {
                await CloseTooBigAsync(cancellationToken);
                throw new WebSocketException(
                    WebSocketError.Faulted,
                    $"A message passed the {MaxMessageSize}-byte limit (WebSocketOptions.MaxMessageSize), "
                    + "so the connection was closed.");
            }

            _message.Write(_chunk.AsSpan(0, result.Count));

            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(_message.WrittenSpan);
            }
        }
    }

    /// <summary>
    /// Tells the server why the connection is going: <c>MessageTooBig</c>. Only the close frame is sent, within
    /// <see cref="CloseTimeout"/>; the server's reply is not awaited, because a server that never ends a message may
    /// never answer either.
    /// </summary>
    private async Task CloseTooBigAsync(CancellationToken cancellationToken)
    {
        // Bounded: a peer that has stopped reading could otherwise hold the send, and the reconnect, until the reader
        // cancels.
        using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(CloseTimeout);
        try
        {
            await _socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Message too big", bounded.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The close frame did not go out in time. The caller drops the connection either way.
        }
        catch (WebSocketException)
        {
            // The connection went away first. The caller drops it either way.
        }
    }

    /// <inheritdoc />
    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        try
        {
            switch (_socket.State)
            {
                case WebSocketState.Open:
                    // Our close: send the frame and wait (bounded by the token) for the server's reply.
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client closing", cancellationToken);
                    break;
                case WebSocketState.CloseReceived:
                    // The server closed first: answer its close frame so the handshake completes.
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Client closing", cancellationToken);
                    break;
                case WebSocketState.None:
                case WebSocketState.Connecting:
                case WebSocketState.CloseSent:
                case WebSocketState.Closed:
                case WebSocketState.Aborted:
                default:
                    // Nothing open to close, or a close already in flight.
                    break;
            }
        }
        catch (WebSocketException)
        {
            // The connection went away while closing. Closed is closed.
        }
    }

    private static int CheckedMaxMessageSize(WebSocketOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxMessageSize < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), options.MaxMessageSize, $"{nameof(WebSocketOptions.MaxMessageSize)} must be positive.");
        }

        return options.MaxMessageSize;
    }

    private static TimeSpan CheckedCloseTimeout(WebSocketOptions options)
    {
        if (options.CloseTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), options.CloseTimeout, $"{nameof(WebSocketOptions.CloseTimeout)} must be positive.");
        }

        return options.CloseTimeout;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _socket.Dispose();
    }
}
