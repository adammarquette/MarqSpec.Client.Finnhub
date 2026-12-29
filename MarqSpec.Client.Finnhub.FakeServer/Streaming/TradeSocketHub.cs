using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using MarqSpec.Client.Finnhub.FakeServer.State;
using Microsoft.AspNetCore.Http;

namespace MarqSpec.Client.Finnhub.FakeServer.Streaming;

/// <summary>
/// The fake trade websocket: Finnhub's <c>?token=</c> handshake, <c>subscribe</c> / <c>unsubscribe</c> frames, and
/// trade frames routed only to the sockets subscribed to their symbol, as Finnhub routes them.
/// </summary>
/// <remarks>
/// It records every handshake and every frame it receives, so a test asserts what reached the server, not what the
/// client says it sent. <see cref="DropAll"/> aborts the TCP connections, which is how a test forces a reconnect.
/// </remarks>
public sealed class TradeSocketHub
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<int, Connection> _connections = new();
    private readonly Lock _lock = new();
    private readonly List<string> _handshakeTokens = [];
    private readonly List<string> _frames = [];
    private int _nextId;
    private int _opened;

    /// <summary>Accepts a websocket on <c>/</c>, or refuses it the way Finnhub refuses a bad token.</summary>
    public async Task AcceptAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string token = context.Request.Query["token"].ToString();
        lock (_lock)
        {
            _handshakeTokens.Add(token);
        }

        if (!string.Equals(token, FakeFinnhubState.AcceptedToken, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using System.Net.WebSockets.WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        Connection connection = new(Interlocked.Increment(ref _nextId), socket, context);
        _connections[connection.Id] = connection;
        Interlocked.Increment(ref _opened);

        try
        {
            await ReceiveLoopAsync(connection, context.RequestAborted);
        }
        finally
        {
            _connections.TryRemove(connection.Id, out _);
        }
    }

    /// <summary>Sends each trade to the sockets subscribed to its symbol, one frame per socket.</summary>
    /// <returns>How many sockets received a frame.</returns>
    public async Task<int> SendTradesAsync(IReadOnlyList<TradeSeed> trades, CancellationToken cancellationToken)
    {
        int delivered = 0;
        foreach (Connection connection in _connections.Values)
        {
            TradeSeed[] mine = [.. trades.Where(t => connection.IsSubscribed(t.S))];
            if (mine.Length == 0)
            {
                continue;
            }

            string frame = JsonSerializer.Serialize(new { type = "trade", data = mine }, _json);
            if (await connection.TrySendAsync(frame, cancellationToken))
            {
                delivered++;
            }
        }

        return delivered;
    }

    /// <summary>Sends a frame verbatim to every open socket (pings, error frames, garbage).</summary>
    /// <returns>How many sockets received it.</returns>
    public async Task<int> SendRawAsync(string frame, CancellationToken cancellationToken)
    {
        int delivered = 0;
        foreach (Connection connection in _connections.Values)
        {
            if (await connection.TrySendAsync(frame, cancellationToken))
            {
                delivered++;
            }
        }

        return delivered;
    }

    /// <summary>Aborts every open connection without a close frame: a dropped network, not a goodbye.</summary>
    /// <returns>How many connections were dropped.</returns>
    public int DropAll()
    {
        int dropped = 0;
        foreach (Connection connection in _connections.Values)
        {
            connection.Abort();
            _connections.TryRemove(connection.Id, out _);
            dropped++;
        }

        return dropped;
    }

    /// <summary>Drops every connection and forgets what was recorded.</summary>
    public void Reset()
    {
        DropAll();
        lock (_lock)
        {
            _handshakeTokens.Clear();
            _frames.Clear();
        }

        Interlocked.Exchange(ref _opened, 0);
    }

    /// <summary>What the hub has seen, for <c>/_control/socket</c>.</summary>
    public SocketSnapshot Snapshot()
    {
        lock (_lock)
        {
            return new SocketSnapshot(
                [.. _handshakeTokens],
                Volatile.Read(ref _opened),
                [.. _connections.Values.OrderBy(c => c.Id).Select(c => new LiveConnection(c.Id, c.Subscriptions()))],
                [.. _frames]);
        }
    }

    private async Task ReceiveLoopAsync(Connection connection, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[4096];
        using MemoryStream message = new();

        while (connection.Socket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await connection.Socket.ReceiveAsync(buffer, cancellationToken);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                return;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await connection.TryCloseAsync();
                return;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            Handle(connection, Encoding.UTF8.GetString(message.ToArray()));
            message.SetLength(0);
        }
    }

    private void Handle(Connection connection, string text)
    {
        string type;
        string? symbol;
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            type = document.RootElement.GetProperty("type").GetString() ?? string.Empty;
            symbol = document.RootElement.TryGetProperty("symbol", out JsonElement s) ? s.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            type = "unreadable";
            symbol = null;
        }

        lock (_lock)
        {
            _frames.Add($"{connection.Id}:{type}:{symbol}");
        }

        if (symbol is null)
        {
            return;
        }

        if (type == "subscribe")
        {
            connection.Subscribe(symbol);
        }
        else if (type == "unsubscribe")
        {
            connection.Unsubscribe(symbol);
        }
    }

    private sealed class Connection(int id, System.Net.WebSockets.WebSocket socket, HttpContext context)
    {
        private readonly HashSet<string> _subscriptions = new(StringComparer.Ordinal);
        private readonly SemaphoreSlim _send = new(1, 1);

        public int Id { get; } = id;

        public System.Net.WebSockets.WebSocket Socket { get; } = socket;

        public bool IsSubscribed(string symbol)
        {
            lock (_subscriptions)
            {
                return _subscriptions.Contains(symbol);
            }
        }

        public IReadOnlyList<string> Subscriptions()
        {
            lock (_subscriptions)
            {
                return [.. _subscriptions.Order(StringComparer.Ordinal)];
            }
        }

        public void Subscribe(string symbol)
        {
            lock (_subscriptions)
            {
                _subscriptions.Add(symbol);
            }
        }

        public void Unsubscribe(string symbol)
        {
            lock (_subscriptions)
            {
                _subscriptions.Remove(symbol);
            }
        }

        public async Task<bool> TrySendAsync(string frame, CancellationToken cancellationToken)
        {
            await _send.WaitAsync(cancellationToken);
            try
            {
                if (Socket.State != WebSocketState.Open)
                {
                    return false;
                }

                await Socket.SendAsync(Encoding.UTF8.GetBytes(frame), WebSocketMessageType.Text, true, cancellationToken);
                return true;
            }
            catch (WebSocketException)
            {
                return false;
            }
            finally
            {
                _send.Release();
            }
        }

        public async Task TryCloseAsync()
        {
            try
            {
                await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
            }
            catch (WebSocketException)
            {
                // The peer is already gone.
            }
        }

        public void Abort()
        {
            context.Abort();
            Socket.Abort();
        }
    }
}

/// <summary>One trade, in Finnhub's wire shape: symbol, price, volume, millisecond epoch, conditions.</summary>
public sealed record TradeSeed(string S, decimal P, decimal V, long T, IReadOnlyList<string>? C = null);

/// <summary>What <c>/_control/socket</c> reports.</summary>
/// <param name="HandshakeTokens">The <c>token</c> query value of every handshake, accepted or refused.</param>
/// <param name="ConnectionsOpened">How many sockets were accepted since the last reset.</param>
/// <param name="Live">The sockets open now, with what each is subscribed to.</param>
/// <param name="Frames">Every frame received, as <c>connection:type:symbol</c>.</param>
public sealed record SocketSnapshot(
    IReadOnlyList<string> HandshakeTokens,
    int ConnectionsOpened,
    IReadOnlyList<LiveConnection> Live,
    IReadOnlyList<string> Frames);

/// <summary>One open socket.</summary>
public sealed record LiveConnection(int Id, IReadOnlyList<string> Subscriptions);
