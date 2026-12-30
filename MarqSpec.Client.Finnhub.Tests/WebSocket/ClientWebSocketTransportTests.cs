using System.Net.WebSockets;
using System.Text;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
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

    // --- The message cap (gh#33) ---

    [Fact]
    public async Task ReceiveAsync_ShouldReturnTheMessage_WhenItIsExactlyAtTheCap()
    {
        byte[] message = Encoding.UTF8.GetBytes("0123456789abcdef");
        ScriptedWebSocket socket = new();
        socket.Enqueue(message[..10], endOfMessage: false);
        socket.Enqueue(message[10..], endOfMessage: true);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask, maxMessageSize: 16);

        string? frame = await transport.ReceiveAsync(CancellationToken.None);

        frame.Should().Be("0123456789abcdef");
        socket.Closes.Should().BeEmpty();
    }

    [Fact]
    public async Task ReceiveAsync_ShouldCloseWithMessageTooBig_AndThrow_WhenAMessagePassesTheCap()
    {
        // A server, or a broken proxy, that never ends a message would otherwise grow the buffer without limit. The
        // transport stops reading at the cap, closes with MessageTooBig and throws, which the stream treats as a drop.
        ScriptedWebSocket socket = new();
        socket.Enqueue(Encoding.UTF8.GetBytes("secret-payload"), endOfMessage: false);
        socket.Enqueue(Encoding.UTF8.GetBytes("more-payload"), endOfMessage: false);
        socket.Enqueue(Encoding.UTF8.GetBytes("never-read"), endOfMessage: true);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask, maxMessageSize: 16);

        Func<Task> receive = () => transport.ReceiveAsync(CancellationToken.None);

        (await receive.Should().ThrowAsync<WebSocketException>())
            .Which.Message.Should().Contain("16").And.Contain("MaxMessageSize").And.NotContain("payload");
        socket.Closes.Should().Equal("output:MessageTooBig");
        socket.PendingReceives.Should().Be(1, "the transport stops reading once the message passes the cap");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldStillThrow_WhenTheMessageTooBigCloseFails()
    {
        ScriptedWebSocket socket = new() { CloseOutputFailure = new WebSocketException("gone") };
        socket.Enqueue(new byte[17], endOfMessage: false);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask, maxMessageSize: 16);

        Func<Task> receive = () => transport.ReceiveAsync(CancellationToken.None);

        (await receive.Should().ThrowAsync<WebSocketException>()).Which.Message.Should().Contain("MaxMessageSize");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldNeverGrowTheBuffer_PastTheCap_WhenOneChunkIsLargerThanIt()
    {
        // The check comes before the write: the gathered message never holds more than the cap, even for a single
        // chunk larger than it.
        ScriptedWebSocket socket = new();
        socket.Enqueue(Encoding.UTF8.GetBytes("0123456789"), endOfMessage: false);
        socket.Enqueue(new byte[100], endOfMessage: false);
        using ClientWebSocketTransport transport = new(socket, (_, _) => Task.CompletedTask, maxMessageSize: 16);

        Func<Task> receive = () => transport.ReceiveAsync(CancellationToken.None);

        await receive.Should().ThrowAsync<WebSocketException>();
        transport.BufferedCount.Should().Be(10, "the over-cap chunk is never written");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldStillThrow_WhenTheMessageTooBigCloseNeverCompletes()
    {
        // A peer that has stopped reading cannot hold the close frame, and so the reconnect, until the reader cancels.
        ScriptedWebSocket socket = new() { CloseOutputHangs = true };
        socket.Enqueue(new byte[17], endOfMessage: false);
        using ClientWebSocketTransport transport = new(
            socket, (_, _) => Task.CompletedTask, maxMessageSize: 16, closeTimeout: TimeSpan.FromMilliseconds(50));

        Func<Task> receive = () => transport.ReceiveAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        (await receive.Should().ThrowAsync<WebSocketException>()).Which.Message.Should().Contain("MaxMessageSize");
    }

    [Fact]
    public async Task ReceiveAsync_ShouldThrowOperationCanceled_WhenTheReaderCancelsDuringTheMessageTooBigClose()
    {
        // The close bound must not swallow the reader's own cancellation: the stream ends on it, it doesn't reconnect.
        ScriptedWebSocket socket = new() { CloseOutputHangs = true };
        socket.Enqueue(new byte[17], endOfMessage: false);
        using ClientWebSocketTransport transport = new(
            socket, (_, _) => Task.CompletedTask, maxMessageSize: 16, closeTimeout: TimeSpan.FromMinutes(5));
        using CancellationTokenSource reader = new(TimeSpan.FromMilliseconds(50));

        Func<Task> receive = () => transport.ReceiveAsync(reader.Token).WaitAsync(TimeSpan.FromSeconds(10));

        await receive.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_ShouldThrow_WhenTheCapIsNotPositive(int maxMessageSize)
    {
        Action act = () => _ = new ClientWebSocketTransport(new WebSocketOptions { MaxMessageSize = maxMessageSize });

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("options").WithMessage("*MaxMessageSize*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_ShouldThrow_WhenTheCloseTimeoutIsNotPositive(int milliseconds)
    {
        Action act = () => _ = new ClientWebSocketTransport(
            new WebSocketOptions { CloseTimeout = TimeSpan.FromMilliseconds(milliseconds) });

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("options").WithMessage("*CloseTimeout*");
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenTheOptionsAreNull()
    {
        Action act = () => _ = new ClientWebSocketTransport(null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("options");
    }

    [Fact]
    public void Constructor_ShouldTakeTheCapAndTheCloseTimeoutFromTheOptions()
    {
        using ClientWebSocketTransport transport = new(
            new WebSocketOptions { MaxMessageSize = 4096, CloseTimeout = TimeSpan.FromSeconds(2) });

        transport.MaxMessageSize.Should().Be(4096);
        transport.CloseTimeout.Should().Be(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Constructor_ShouldDefaultTheCapToTheWebSocketOptionsDefault()
    {
        using ClientWebSocketTransport transport = new();

        WebSocketOptions defaults = new();
        transport.MaxMessageSize.Should().Be(defaults.MaxMessageSize);
        transport.CloseTimeout.Should().Be(defaults.CloseTimeout);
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
}
