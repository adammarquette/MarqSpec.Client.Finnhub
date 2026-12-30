using System.Net.WebSockets;
using System.Text;
using FluentAssertions;

namespace MarqSpec.Client.Finnhub.Tests.WebSocket;

/// <summary>
/// A <see cref="System.Net.WebSockets.WebSocket"/> that plays back scripted receive chunks, so the production transport
/// can be driven without a network. Shared by the transport's own tests and the stream tests that run through it.
/// </summary>
internal sealed class ScriptedWebSocket : System.Net.WebSockets.WebSocket
{
    private readonly Queue<Func<ArraySegment<byte>, WebSocketReceiveResult>> _receives = new();

    public List<string> Sent { get; } = [];

    /// <summary>How many scripted receives have not been read yet.</summary>
    public int PendingReceives => _receives.Count;

    public List<string> Closes { get; } = [];

    public int DisposeCount { get; private set; }

    public Exception? CloseFailure { get; init; }

    public Exception? CloseOutputFailure { get; init; }

    /// <summary>When set, a close-output send never completes until its token is cancelled.</summary>
    public bool CloseOutputHangs { get; init; }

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
        if (CloseOutputFailure is not null)
        {
            throw CloseOutputFailure;
        }

        if (CloseOutputHangs)
        {
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }

        Closes.Add($"output:{closeStatus}");
        ScriptedState = WebSocketState.Closed;
        return Task.CompletedTask;
    }

    public override void Abort() => ScriptedState = WebSocketState.Aborted;

    public override void Dispose() => DisposeCount++;
}
