using System.Buffers;
using System.Net.WebSockets;
using System.Text;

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
/// </remarks>
public sealed class ClientWebSocketTransport : IFinnhubWebSocket
{
    private const int ReceiveChunkSize = 8192;

    private readonly System.Net.WebSockets.WebSocket _socket;
    private readonly Func<Uri, CancellationToken, Task> _connect;
    private readonly byte[] _chunk = new byte[ReceiveChunkSize];
    private readonly ArrayBufferWriter<byte> _message = new(ReceiveChunkSize);
    private bool _disposed;

    /// <summary>Creates a transport over a new, unconnected <see cref="ClientWebSocket"/>.</summary>
    public ClientWebSocketTransport()
        : this(new ClientWebSocket())
    {
    }

    /// <summary>The seam the unit tests use: any <see cref="System.Net.WebSockets.WebSocket"/> plus how to connect it.</summary>
    internal ClientWebSocketTransport(
        System.Net.WebSockets.WebSocket socket, Func<Uri, CancellationToken, Task> connect)
    {
        _socket = socket;
        _connect = connect;
    }

    private ClientWebSocketTransport(ClientWebSocket socket)
        : this(socket, socket.ConnectAsync)
    {
    }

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

            _message.Write(_chunk.AsSpan(0, result.Count));

            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(_message.WrittenSpan);
            }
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
