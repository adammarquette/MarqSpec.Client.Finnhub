using System.Net.WebSockets;
using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests.WebSocket;

/// <summary>
/// How the trade stream behaves when the connection misbehaves (gh#25): backoff instead of a tight loop, retry
/// instead of a dead stream, error frames surfaced, sends that never race a reconnect, a close frame on the way out,
/// and a status a consumer can watch. None of it may ever put the token in a log line or an event.
/// </summary>
public class FinnhubQuoteStreamHardeningTests
{
    private const string Token = "token-not-a-secret";
    private static readonly TimeSpan _initial = TimeSpan.FromMilliseconds(2);
    private static readonly TimeSpan _max = TimeSpan.FromMilliseconds(8);
    private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(5);

    private readonly RecordingLogger<FinnhubQuoteStream> _logger = new();
    private readonly RecordingTimeProvider _time = new();
    private readonly List<FinnhubConnectionStatusChangedEventArgs> _statuses = [];
    private readonly List<string> _errors = [];

    // --- Backoff ---

    [Fact]
    public async Task ReadAsync_ShouldBackOffExponentiallyUpToTheCap_WhenTheSocketKeepsClosingAtOnce()
    {
        // A bad token or a server reject closes the socket straight after connect. Without a delay that is a tight
        // connect loop against Finnhub; with one, the gap doubles until it reaches the cap.
        using FinnhubQuoteStream stream = Stream(
            ClosesAtOnce(), ClosesAtOnce(), ClosesAtOnce(), ClosesAtOnce(), Delivers(Trade("SPY", 500m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        TimeSpan[] expected = [_initial, _initial * 2, _max, _max];
        RetryDelays().Should().Equal(expected);
        _time.DueTimes.Where(due => due < _closeTimeout).Should().Equal(expected, "every announced delay is awaited");
    }

    [Fact]
    public async Task ReadAsync_ShouldKeepTheReconnectSettingsItStartedWith_WhenTheOptionsChangeAfterwards()
    {
        // gh#62: the settings were validated when the stream was built. An edit to the live options object afterwards,
        // even an invalid one, must not reach a reconnect, where a negative delay would end the read.
        IOptions<FinnhubOptions> options = Options();
        using FinnhubQuoteStream stream = Stream([], options, ClosesAtOnce(), Delivers(Trade("SPY", 500m)));
        options.Value.WebSocketOptions.InitialReconnectDelay = TimeSpan.FromSeconds(-1);
        options.Value.WebSocketOptions.MaxReconnectDelay = TimeSpan.FromSeconds(-1);
        options.Value.WebSocketOptions.CloseTimeout = TimeSpan.FromSeconds(-1);

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        RetryDelays().Should().Equal(_initial);
        _logger.Entries.Should().NotContain(
            entry => entry.Message.Contains("close did not complete"),
            "the close runs on the close timeout it started with, not the negative one set later");
    }

    [Fact]
    public async Task ReadAsync_ShouldResetTheBackoff_WhenAConnectionDeliversAFrame()
    {
        // A frame proves the connection worked. The next drop starts again from the initial delay rather than
        // inheriting the long wait of an earlier outage.
        using FinnhubQuoteStream stream = Stream(
            ClosesAtOnce(),
            ClosesAtOnce(),
            new FakeQuoteSocket(1, Trade("SPY", 500m)),
            Delivers(Trade("SPY", 501m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 2);

        trades.Select(trade => trade.Price).Should().Equal(500m, 501m);
        RetryDelays().Should().Equal(_initial, _initial * 2, _initial);
    }

    [Fact]
    public async Task ReadAsync_ShouldKeepBackingOff_WhenAConnectionOnlyDeliversAnErrorFrameBeforeClosing()
    {
        // A rejected token arrives as an error frame and then a close. That frame proves nothing about the
        // connection, so it must not reset the backoff -- otherwise a bad token reconnects every initial delay forever.
        const string rejected = """{"type":"error","msg":"Invalid API key"}""";
        using FinnhubQuoteStream stream = Stream(
            new FakeQuoteSocket(1, rejected),
            new FakeQuoteSocket(1, rejected),
            new FakeQuoteSocket(1, rejected),
            Delivers(Trade("SPY", 500m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        RetryDelays().Should().Equal(_initial, _initial * 2, _max);
    }

    [Fact]
    public async Task ReadAsync_ShouldResetTheBackoff_WhenAConnectionDeliversAPing()
    {
        using FinnhubQuoteStream stream = Stream(
            ClosesAtOnce(),
            new FakeQuoteSocket(1, """{"type":"ping"}"""),
            Delivers(Trade("SPY", 500m)));

        await ReadAsync(stream, count: 1);

        RetryDelays().Should().Equal(_initial, _initial);
    }

    // --- A failed reconnect does not end the stream ---

    [Fact]
    public async Task ReadAsync_ShouldRetryAndResubscribe_WhenConnectThrows()
    {
        List<FakeQuoteSocket> built = [];
        using FinnhubQuoteStream stream = Stream(
            built,
            new FakeQuoteSocket { ConnectFailure = new WebSocketException("server refused the upgrade") },
            Delivers(Trade("SPY", 500m)));
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        built[1].Sent.Should().Contain(frame => frame.Contains("\"symbol\":\"SPY\"", StringComparison.Ordinal));
        _statuses.Should().Contain(status =>
            status.Status == FinnhubConnectionStatus.Reconnecting
            && status.Reason != null
            && status.Reason.Contains("server refused the upgrade", StringComparison.Ordinal));
        _logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task ReadAsync_ShouldReconnect_WhenResubscribingFails()
    {
        using FinnhubQuoteStream stream = Stream(
            new FakeQuoteSocket { SendFailure = new WebSocketException("connection reset") },
            Delivers(Trade("SPY", 500m)));
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
    }

    [Fact]
    public async Task ReadAsync_ShouldReconnect_WhenReceiveThrows()
    {
        using FinnhubQuoteStream stream = Stream(
            new FakeQuoteSocket(1, Trade("SPY", 500m)) { ReceiveFailure = new IOException("connection reset") },
            Delivers(Trade("SPY", 501m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 2);

        trades.Select(trade => trade.Price).Should().Equal(500m, 501m);
    }

    [Fact]
    public async Task ReadAsync_ShouldDropAndReconnect_WhenAMessagePassesTheCap()
    {
        // The cap through the production transport (gh#33): an endless message closes that socket with MessageTooBig,
        // the stream backs off and reconnects, and the reason says why without carrying the payload.
        ScriptedWebSocket oversized = new();
        oversized.Enqueue(System.Text.Encoding.UTF8.GetBytes("payload-that-never-ends"), endOfMessage: false);
        ScriptedWebSocket healthy = new();
        healthy.Enqueue(System.Text.Encoding.UTF8.GetBytes(Trade("SPY", 500m)), endOfMessage: true);
        Queue<IFinnhubWebSocket> script = new(
        [
            new ClientWebSocketTransport(oversized, (_, _) => Task.CompletedTask, maxMessageSize: 16),
            new ClientWebSocketTransport(healthy, (_, _) => Task.CompletedTask, maxMessageSize: 1024),
        ]);
        using FinnhubQuoteStream stream = new(
            () => script.Count > 0 ? script.Dequeue() : new FakeQuoteSocket { StayOpen = true },
            Options(),
            _logger,
            _time);
        stream.ConnectionStatusChanged += (_, status) =>
        {
            lock (_statuses)
            {
                _statuses.Add(status);
            }
        };

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle().Which.Price.Should().Be(500m);
        oversized.Closes.Should().Equal("output:MessageTooBig");
        FinnhubConnectionStatusChangedEventArgs reconnect = _statuses.First(
            status => status.Status == FinnhubConnectionStatus.Reconnecting);
        reconnect.RetryDelay.Should().Be(_initial);
        reconnect.Reason.Should().Contain("MaxMessageSize").And.NotContain("payload");
        _logger.Entries.Should().NotContain(entry => entry.Message.Contains("payload"));
    }

    [Fact]
    public async Task ReadAsync_ShouldBackOffExponentially_WhenEveryConnectionSendsAnOversizedMessage()
    {
        // An oversized message is a drop like any other, so a server that keeps sending one gets the usual growing
        // backoff, never a tight reconnect loop.
        Queue<IFinnhubWebSocket> script = new(
        [
            Oversized(),
            Oversized(),
            new FakeQuoteSocket(1, Trade("SPY", 500m)) { StayOpen = true },
        ]);
        using FinnhubQuoteStream stream = new(
            () => script.Count > 0 ? script.Dequeue() : new FakeQuoteSocket { StayOpen = true },
            Options(),
            _logger,
            _time);
        stream.ConnectionStatusChanged += (_, status) =>
        {
            lock (_statuses)
            {
                _statuses.Add(status);
            }
        };

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        RetryDelays().Should().Equal(_initial, _initial * 2);

        static ClientWebSocketTransport Oversized()
        {
            ScriptedWebSocket socket = new();
            socket.Enqueue(new byte[32], endOfMessage: false);
            return new ClientWebSocketTransport(socket, (_, _) => Task.CompletedTask, maxMessageSize: 16);
        }
    }

    [Fact]
    public async Task ReadAsync_ShouldNeverLogOrRaiseTheToken_WhenAFailureMessageCarriesIt()
    {
        // The connect URI holds the token (R-8). An exception or an error frame that echoes it must be redacted
        // before it reaches a log line or an event a consumer will log.
        using FinnhubQuoteStream stream = Stream(
            new FakeQuoteSocket { ConnectFailure = new WebSocketException($"GET wss://stream.invalid/?token={Token} failed") },
            Delivers($$"""{"type":"error","msg":"Invalid token {{Token}}"}""", Trade("SPY", 500m)));

        await ReadAsync(stream, count: 1);

        _logger.Entries.Should().NotContain(entry => entry.Message.Contains(Token, StringComparison.Ordinal));
        _statuses.Should().NotContain(status => status.Reason != null && status.Reason.Contains(Token, StringComparison.Ordinal));
        _errors.Should().ContainSingle().Which.Should().NotContain(Token).And.Contain("[redacted]");
    }

    // --- Error frames ---

    [Fact]
    public async Task ReadAsync_ShouldRaiseAndLogErrorFrames_AndKeepStreaming()
    {
        // Finnhub reports problems -- an over-cap subscribe, an unknown symbol -- in-band. Dropping them silently
        // made a misconfiguration look like a quiet market. Pings stay silent: they are not problems.
        using FinnhubQuoteStream stream = Stream(Delivers(
            """{"type":"ping"}""",
            """{"type":"error","msg":"Subscribing to too many symbols"}""",
            Trade("SPY", 500m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        _errors.Should().Equal("Subscribing to too many symbols");
        _logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Warning)
            .Which.Message.Should().Contain("Subscribing to too many symbols");
    }

    // --- Connection status ---

    [Fact]
    public async Task ReadAsync_ShouldReportEachConnectionTransition()
    {
        using FinnhubQuoteStream stream = Stream(ClosesAtOnce(), Delivers(Trade("SPY", 500m)));
        stream.ConnectionStatus.Should().Be(FinnhubConnectionStatus.Disconnected);

        await ReadAsync(stream, count: 1);

        _statuses.Select(status => status.Status).Should().Equal(
            FinnhubConnectionStatus.Connecting,
            FinnhubConnectionStatus.Connected,
            FinnhubConnectionStatus.Reconnecting,
            FinnhubConnectionStatus.Connecting,
            FinnhubConnectionStatus.Connected,
            FinnhubConnectionStatus.Disconnected);
        _statuses.Select(status => status.ConsecutiveFailures).Should().Equal(0, 0, 1, 1, 1, 0);
        stream.ConnectionStatus.Should().Be(FinnhubConnectionStatus.Disconnected);
    }

    [Fact]
    public async Task ReadAsync_ShouldKeepStreaming_WhenAnEventHandlerThrows()
    {
        // A consumer's handler is not allowed to kill the feed: it runs on the reader's loop, so its exception is
        // logged and contained.
        using FinnhubQuoteStream stream = Stream(Delivers(
            """{"type":"error","msg":"boom"}""", Trade("SPY", 500m)));
        stream.ConnectionStatusChanged += (_, _) => throw new InvalidOperationException("handler bug");
        stream.ErrorReceived += (_, _) => throw new InvalidOperationException("handler bug");

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        _logger.Entries.Should().Contain(entry => entry.Level == LogLevel.Error);
    }

    // --- The socket swap is locked ---

    [Fact]
    public async Task SubscribeAsync_ShouldWaitForAReconnectToFinish_RatherThanRaceTheSocketSwap()
    {
        // The old stream read its socket field outside the gate while a reconnect disposed and replaced it: a
        // subscribe could land on a disposed socket, or on the new one before it was open and be lost.
        TaskCompletionSource connect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeQuoteSocket first = new(1, Trade("SPY", 500m));
        FakeQuoteSocket second = new(1, Trade("QQQ", 400m)) { ConnectGate = connect, StayOpen = true };
        using FinnhubQuoteStream stream = Stream(first, second);
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        (await reader.MoveNextAsync()).Should().BeTrue();
        ValueTask<bool> next = reader.MoveNextAsync();
        await second.ConnectStarted.Task.WaitAsync(stop.Token);

        Task subscribe = stream.SubscribeAsync("QQQ", stop.Token);
        await Task.Delay(50, stop.Token);
        subscribe.IsCompleted.Should().BeFalse("the reconnect holds the socket");

        connect.SetResult();
        await subscribe;
        (await next).Should().BeTrue();

        first.Disposed.Should().BeTrue();
        first.Sent.Should().NotContain(frame => frame.Contains("QQQ", StringComparison.Ordinal));
        second.Sent.Should().Contain(frame => frame.Contains("\"symbol\":\"QQQ\"", StringComparison.Ordinal));
        await stop.CancelAsync();
    }

    [Fact]
    public async Task SubscribeAsync_ShouldKeepTheSymbol_WhenTheSendFailsOnADroppingSocket()
    {
        // The set is the client's. A send that fails because the socket is going away is repaired by the reconnect,
        // which replays the whole set -- so the caller is not handed a transport fault for it.
        FakeQuoteSocket socket = Delivers(Trade("SPY", 500m));
        using FinnhubQuoteStream stream = Stream(socket);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        (await reader.MoveNextAsync()).Should().BeTrue();
        socket.SendFailure = new WebSocketException("connection reset");

        Func<Task> subscribe = () => stream.SubscribeAsync("QQQ", CancellationToken.None);

        await subscribe.Should().NotThrowAsync();
        stream.Subscribed.Should().Contain("QQQ");
        await stop.CancelAsync();
    }

    [Fact]
    public async Task UnsubscribeAsync_ShouldSendTheUnsubscribeFrame_WhenConnected()
    {
        FakeQuoteSocket socket = Delivers(Trade("SPY", 500m));
        using FinnhubQuoteStream stream = Stream(socket);
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        await using IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        (await reader.MoveNextAsync()).Should().BeTrue();

        await stream.UnsubscribeAsync("SPY", CancellationToken.None);

        socket.Sent.Should().Contain("""{"type":"unsubscribe","symbol":"SPY"}""");
        await stop.CancelAsync();
    }

    // --- Graceful close ---

    [Fact]
    public async Task ReadAsync_ShouldCloseTheSocketGracefully_WhenTheReaderStops()
    {
        List<FakeQuoteSocket> built = [];
        using FinnhubQuoteStream stream = Stream(built, Delivers(Trade("SPY", 500m)));

        await ReadAsync(stream, count: 1);

        built.Should().ContainSingle().Which.CloseCount.Should().Be(1);
        built[0].Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task DisposeAsync_ShouldCloseTheSocketGracefully_AndRefuseFurtherReads()
    {
        FakeQuoteSocket socket = Delivers(Trade("SPY", 500m));
        FinnhubQuoteStream stream = Stream(socket);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        (await reader.MoveNextAsync()).Should().BeTrue();

        await stream.DisposeAsync();
        await stop.CancelAsync();
        await reader.DisposeAsync();

        socket.CloseCount.Should().Be(1);
        socket.Disposed.Should().BeTrue();
        stream.ConnectionStatus.Should().Be(FinnhubConnectionStatus.Disconnected);
        Func<Task> read = async () => await stream.ReadAsync(CancellationToken.None).GetAsyncEnumerator().MoveNextAsync();
        await read.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task ReadAsync_ShouldStillReleaseTheSocket_WhenTheCloseFails()
    {
        // A close that times out or faults must not leak the socket or surface to the reader that stopped.
        FakeQuoteSocket socket = new(1, Trade("SPY", 500m))
        {
            StayOpen = true,
            CloseFailure = new OperationCanceledException("close timed out"),
        };
        using FinnhubQuoteStream stream = Stream(socket);

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        socket.Disposed.Should().BeTrue();
        _logger.Entries.Should().Contain(entry => entry.Message.Contains("close timed out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dispose_ShouldReleaseTheSocketWithoutClosing_AndRefuseFurtherReads()
    {
        FakeQuoteSocket socket = Delivers(Trade("SPY", 500m));
        FinnhubQuoteStream stream = Stream(socket);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
        (await reader.MoveNextAsync()).Should().BeTrue();

        stream.Dispose();
        stream.Dispose();
        await stop.CancelAsync();
        await reader.DisposeAsync();

        socket.Disposed.Should().BeTrue();
        socket.CloseCount.Should().Be(0);
        Func<Task> read = async () => await stream.ReadAsync(CancellationToken.None).GetAsyncEnumerator().MoveNextAsync();
        await read.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task Dispose_ShouldWakeAReaderWaitingOutABackoff()
    {
        // A reader asleep in a long backoff must not hold on until the delay ends: disposing the stream ends the
        // read promptly, with no further connect attempt.
        List<FakeQuoteSocket> built = [];
        TaskCompletionSource reconnecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FinnhubQuoteStream stream = Stream(built, Options(TimeSpan.FromHours(1)), ClosesAtOnce());
        stream.ConnectionStatusChanged += (_, status) =>
        {
            if (status.Status == FinnhubConnectionStatus.Reconnecting)
            {
                reconnecting.TrySetResult();
            }
        };

        IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        ValueTask<bool> next = reader.MoveNextAsync();
        await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        stream.Dispose();

        (await next.AsTask().WaitAsync(TimeSpan.FromSeconds(10))).Should().BeFalse();
        await reader.DisposeAsync();
        built.Should().ContainSingle("no reconnect is attempted once the stream is disposed");
        stream.ConnectionStatus.Should().Be(FinnhubConnectionStatus.Disconnected);
    }

    [Fact]
    public async Task DisposeAsync_ShouldWakeAReaderWaitingOutABackoff()
    {
        TaskCompletionSource reconnecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FinnhubQuoteStream stream = Stream([], Options(TimeSpan.FromHours(1)), ClosesAtOnce());
        stream.ConnectionStatusChanged += (_, status) =>
        {
            if (status.Status == FinnhubConnectionStatus.Reconnecting)
            {
                reconnecting.TrySetResult();
            }
        };

        IAsyncEnumerator<FinnhubTrade> reader = stream.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        ValueTask<bool> next = reader.MoveNextAsync();
        await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await stream.DisposeAsync();

        (await next.AsTask().WaitAsync(TimeSpan.FromSeconds(10))).Should().BeFalse();
        await reader.DisposeAsync();
    }

    [Fact]
    public async Task ReadAsync_ShouldSkipFramesOfAnUnknownType()
    {
        using FinnhubQuoteStream stream = Stream(Delivers("""{"type":"news","data":[]}""", Trade("SPY", 500m)));

        List<FinnhubTrade> trades = await ReadAsync(stream, count: 1);

        trades.Should().ContainSingle();
        _errors.Should().BeEmpty();
    }

    // --- Helpers ---

    private static FakeQuoteSocket ClosesAtOnce() => new();

    private static FakeQuoteSocket Delivers(params string[] frames) => new(frames.Length, frames) { StayOpen = true };

    private static string Trade(string symbol, decimal price) =>
        $$"""{"type":"trade","data":[{"s":"{{symbol}}","p":{{price}},"v":10,"t":1767225600000}]}""";

    private static IOptions<FinnhubOptions> Options(TimeSpan? reconnectDelay = null) =>
        TestOptions.Create(new FinnhubOptions
        {
            ApiKey = Token,
            WebsocketUrl = "wss://stream.invalid",
            WebSocketOptions = new WebSocketOptions
            {
                InitialReconnectDelay = reconnectDelay ?? _initial,
                MaxReconnectDelay = reconnectDelay ?? _max,
                CloseTimeout = _closeTimeout,
            },
        });

    private static async Task<List<FinnhubTrade>> ReadAsync(FinnhubQuoteStream stream, int count)
    {
        // The timeout is a hang guard only: a stream that stops yielding ends the read, and the assertions fail
        // with what did arrive instead of the run hanging.
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        List<FinnhubTrade> trades = [];
        await foreach (FinnhubTrade trade in stream.ReadAsync(stop.Token))
        {
            trades.Add(trade);
            if (trades.Count == count)
            {
                await stop.CancelAsync();
            }
        }

        return trades;
    }

    private IEnumerable<TimeSpan> RetryDelays() =>
        _statuses
            .Where(status => status.Status == FinnhubConnectionStatus.Reconnecting)
            .Select(status => status.RetryDelay ?? TimeSpan.Zero);

    private FinnhubQuoteStream Stream(params FakeQuoteSocket[] script) => Stream([], script);

    private FinnhubQuoteStream Stream(List<FakeQuoteSocket> built, params FakeQuoteSocket[] script) =>
        Stream(built, Options(), script);

    private FinnhubQuoteStream Stream(
        List<FakeQuoteSocket> built, IOptions<FinnhubOptions> options, params FakeQuoteSocket[] script)
    {
        int next = 0;
        FinnhubQuoteStream stream = new(
            () =>
            {
                // Past the script, a socket that connects and idles: the test cancels before it matters.
                FakeQuoteSocket socket = next < script.Length ? script[next] : new FakeQuoteSocket { StayOpen = true };
                next++;
                built.Add(socket);
                return socket;
            },
            options,
            _logger,
            _time);

        stream.ConnectionStatusChanged += (_, status) =>
        {
            lock (_statuses)
            {
                _statuses.Add(status);
            }
        };
        stream.ErrorReceived += (_, error) =>
        {
            lock (_errors)
            {
                _errors.Add(error.Message);
            }
        };
        return stream;
    }
}
