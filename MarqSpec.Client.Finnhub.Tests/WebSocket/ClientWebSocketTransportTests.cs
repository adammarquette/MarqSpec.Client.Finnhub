using System.Net.WebSockets;
using System.Text;
using FluentAssertions;
using MarqSpec.Client.Finnhub.WebSocket;

namespace MarqSpec.Client.Finnhub.Tests.WebSocket;

/// <summary>
/// The production transport's framing (gh#25), driven through a scripted <see cref="System.Net.WebSockets.WebSocket"/> —
/// no network. The defect it guards: each receive chunk was decoded on its own, so a multi-byte character split
/// across chunks came out as replacement characters.
/// </summary>
public class ClientWebSocketTransportTests
{
    [Fact]
    public async Task ReceiveAsync_ShouldDecodeAMultiByteCharacterSplitAcrossChunks()
    {
        byte[] message = Encoding.UTF8.GetBytes("""{"msg":"€ café"}""");
        int split = Array.IndexOf(message, (byte)0xE2) + 1; // one byte into the three-byte euro sign
        ScriptedWebSocket socket = new();
        socket.Enqueue(message[..split], endOfMessage: false);
        socket.Enqueue(message[split..], endOfMessage: true);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        string? frame = await transport.ReceiveAsync(CancellationToken.None);

        frame.Should().Be("""{"msg":"€ café"}""");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldStartEachMessageEmpty_WhenMessagesFollowOneAnother()
    {
        ScriptedWebSocket socket = new();
        socket.Enqueue(Encoding.UTF8.GetBytes("""{"type":"ping"}"""), endOfMessage: true);
        socket.Enqueue(Encoding.UTF8.GetBytes("""{"type":"trade"}"""), endOfMessage: true);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        string? first = await transport.ReceiveAsync(CancellationToken.None);
        string? second = await transport.ReceiveAsync(CancellationToken.None);

        first.Should().Be("""{"type":"ping"}""");
        second.Should().Be("""{"type":"trade"}""");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldReturnNull_WhenTheServerCloses()
    {
        ScriptedWebSocket socket = new();
        socket.EnqueueClose();
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        string? frame = await transport.ReceiveAsync(CancellationToken.None);

        frame.Should().BeNull();
    }

    [Fact]
    public async Task ReceiveAsync_ShouldReturnNull_WhenTheConnectionDrops()
    {
        ScriptedWebSocket socket = new();
        socket.EnqueueFailure(new WebSocketException("connection reset"));
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        string? frame = await transport.ReceiveAsync(CancellationToken.None);

        frame.Should().BeNull();
    }

    [Fact]
    public async Task SendAsync_ShouldSendOneUtf8TextFrame()
    {
        ScriptedWebSocket socket = new();
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        await transport.SendAsync("""{"symbol":"€"}""", CancellationToken.None);

        socket.Sent.Should().ContainSingle().Which.Should().Be("""{"symbol":"€"}""");
    }

    [Fact]
    public async Task ConnectAsync_ShouldOpenTheGivenUri()
    {
        Uri? opened = null;
        using ClientWebSocketTransport transport = new(new ScriptedWebSocket(), (uri, _) =>
        {
            opened = uri;
            return Task.CompletedTask;
        });

        await transport.ConnectAsync(new Uri("wss://stream.invalid"), CancellationToken.None);

        opened.Should().Be(new Uri("wss://stream.invalid"));
        transport.IsOpen.Should().BeTrue();
    }

    [Fact]
    public async Task CloseAsync_ShouldSendANormalClose_WhenOpen()
    {
        ScriptedWebSocket socket = new();
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        await transport.CloseAsync(CancellationToken.None);

        socket.Closes.Should().Equal("close:NormalClosure");
        transport.IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task CloseAsync_ShouldCompleteTheHandshake_WhenTheServerClosedFirst()
    {
        ScriptedWebSocket socket = new() { ScriptedState = WebSocketState.CloseReceived };
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        await transport.CloseAsync(CancellationToken.None);

        socket.Closes.Should().Equal("output:NormalClosure");
    }

    [Theory]
    [InlineData(WebSocketState.None)]
    [InlineData(WebSocketState.Closed)]
    [InlineData(WebSocketState.Aborted)]
    public async Task CloseAsync_ShouldDoNothing_WhenThereIsNoConnectionToClose(WebSocketState state)
    {
        ScriptedWebSocket socket = new() { ScriptedState = state };
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        await transport.CloseAsync(CancellationToken.None);

        socket.Closes.Should().BeEmpty();
    }

    [Fact]
    public async Task CloseAsync_ShouldNotThrow_WhenTheConnectionDropsMidClose()
    {
        ScriptedWebSocket socket = new() { CloseFailure = new WebSocketException("connection reset") };
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        Func<Task> close = () => transport.CloseAsync(CancellationToken.None);

        await close.Should().NotThrowAsync();
    }

    [Fact]
    public void Dispose_ShouldDisposeTheSocket_AndBeIdempotent()
    {
        ScriptedWebSocket socket = new();
        ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask);

        transport.Dispose();
        transport.Dispose();

        socket.DisposeCount.Should().Be(1);
    }

    [Fact]
    public void Constructor_ShouldBuildAClientWebSocket_ThatIsNotYetOpen()
    {
        using ClientWebSocketTransport transport = new();

        transport.IsOpen.Should().BeFalse();
    }

    /// <summary>A <see cref="System.Net.WebSockets.WebSocket"/> that plays back scripted receive chunks.</summary>
    private sealed class ScriptedWebSocket : System.Net.WebSockets.WebSocket
    {
        private readonly Queue<Func<ArraySegment<byte>, WebSocketReceiveResult>> _receives = new();

        public List<string> Sent { get; } = [];

        public List<string> Closes { get; } = [];

        public int DisposeCount { get; private set; }

        public Exception? CloseFailure { get; init; }

        public WebSocketState ScriptedState { get; set; } = WebSocketState.Open;

        public override WebSocketState State => ScriptedState;

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override string? SubProtocol => null;

        public void Enqueue(byte[] chunk, bool endOfMessage) =>
            _receives.Enqueue(buffer =>
            {
                chunk.CopyTo(buffer.Array!, buffer.Offset);
                return new WebSocketReceiveResult(chunk.Length, WebSocketMessageType.Text, endOfMessage);
            });

        public void EnqueueClose() =>
            _receives.Enqueue(_ => new WebSocketReceiveResult(
                0, WebSocketMessageType.Close, true, WebSocketCloseStatus.NormalClosure, "bye"));

        public void EnqueueFailure(Exception failure) => _receives.Enqueue(_ => throw failure);

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            Task.FromResult(_receives.Dequeue()(buffer));

        public override Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            messageType.Should().Be(WebSocketMessageType.Text);
            endOfMessage.Should().BeTrue();
            Sent.Add(Encoding.UTF8.GetString(buffer));
            return Task.CompletedTask;
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            if (CloseFailure is not null)
            {
                throw CloseFailure;
            }

            Closes.Add($"close:{closeStatus}");
            ScriptedState = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            Closes.Add($"output:{closeStatus}");
            ScriptedState = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override void Abort() => ScriptedState = WebSocketState.Aborted;

        public override void Dispose() => DisposeCount++;
    }
}
