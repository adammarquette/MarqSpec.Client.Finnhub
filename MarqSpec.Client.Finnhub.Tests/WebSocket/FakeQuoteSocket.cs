using MarqSpec.Client.Finnhub.WebSocket;

namespace MarqSpec.Client.Finnhub.Tests.WebSocket;

/// <summary>
/// A scripted <see cref="IFinnhubWebSocket"/>: yields its frames, reports closed once, then idles until cancelled.
/// </summary>
/// <remarks>
/// Each knob reproduces one way a real connection goes wrong — a connect that throws, a send that throws, a receive
/// that throws, a connect that hangs — so the stream's recovery can be driven without a network.
/// </remarks>
internal sealed class FakeQuoteSocket : IFinnhubWebSocket
{
    private readonly Queue<string> _frames;
    private readonly int _closeAfterFrames;
    private readonly object _sync = new();
    private int _delivered;
    private bool _closed;
    private bool _disposed;

    public FakeQuoteSocket(int closeAfterFrames = 0, params string[] frames)
    {
        _frames = new Queue<string>(frames);
        _closeAfterFrames = closeAfterFrames;
    }

    /// <summary>Thrown from <see cref="ConnectAsync"/> instead of opening.</summary>
    public Exception? ConnectFailure { get; init; }

    /// <summary>When set, <see cref="ConnectAsync"/> waits for it before opening.</summary>
    public TaskCompletionSource? ConnectGate { get; init; }

    /// <summary>Signalled when <see cref="ConnectAsync"/> is entered.</summary>
    public TaskCompletionSource ConnectStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Thrown from every <see cref="SendAsync"/> while set.</summary>
    public Exception? SendFailure { get; set; }

    /// <summary>Thrown from <see cref="CloseAsync"/> after it is counted.</summary>
    public Exception? CloseFailure { get; init; }

    /// <summary>Once the frames run out, idle until cancelled instead of reporting a close.</summary>
    public bool StayOpen { get; init; }

    /// <summary>Thrown from <see cref="ReceiveAsync"/> once the frames run out, instead of reporting a close.</summary>
    public Exception? ReceiveFailure { get; init; }

    public List<string> Sent
    {
        get
        {
            lock (_sync)
            {
                return [.. SentFrames];
            }
        }
    }

    public int CloseCount { get; private set; }

    public bool Disposed => _disposed;

    public bool IsOpen { get; private set; }

    private List<string> SentFrames { get; } = [];

    public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken)
    {
        ConnectStarted.TrySetResult();
        if (ConnectGate is not null)
        {
            await ConnectGate.Task.WaitAsync(cancellationToken);
        }

        if (ConnectFailure is not null)
        {
            throw ConnectFailure;
        }

        IsOpen = true;
    }

    public Task SendAsync(string text, CancellationToken cancellationToken)
    {
        // A real socket refuses a send once it is disposed. The stream must never get here -- the gate is what
        // stops a subscribe from reaching a socket that a reconnect is tearing down.
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (SendFailure is not null)
        {
            throw SendFailure;
        }

        lock (_sync)
        {
            SentFrames.Add(text);
        }

        return Task.CompletedTask;
    }

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        if (_delivered < _closeAfterFrames && _frames.Count > 0)
        {
            _delivered++;
            return _frames.Dequeue();
        }

        if (StayOpen)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        // Signal the close (or the fault) EXACTLY once. That is what drives the stream to reconnect -- repeating it
        // would spin new sockets forever, and never signalling would hang the test instead of exercising it.
        if (!_closed)
        {
            _closed = true;
            IsOpen = false;
            if (ReceiveFailure is not null)
            {
                throw ReceiveFailure;
            }

            return null;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        return null;
    }

    public Task CloseAsync(CancellationToken cancellationToken)
    {
        CloseCount++;
        IsOpen = false;
        return CloseFailure is null ? Task.CompletedTask : Task.FromException(CloseFailure);
    }

    public void Dispose()
    {
        _disposed = true;
        IsOpen = false;
    }
}
