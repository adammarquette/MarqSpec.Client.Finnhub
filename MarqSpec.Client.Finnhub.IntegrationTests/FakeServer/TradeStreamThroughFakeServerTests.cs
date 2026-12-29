using FluentAssertions;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.FakeServer.Streaming;
using MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.FakeServer;

/// <summary>
/// The trade stream, resolved from <c>AddFinnhubClient</c> with its real <c>ClientWebSocket</c> transport, against
/// the fake Finnhub websocket (gh#26). Subscriptions are asserted from what the server holds, so a client cannot
/// pass by believing it is subscribed.
/// </summary>
[Collection(FakeFinnhubCollection.Name)]
[Trait("Category", "Integration")]
public sealed class TradeStreamThroughFakeServerTests(FakeFinnhubFixture fake) : IAsyncLifetime
{
    private const long Epoch = 1767225600123;

    public Task InitializeAsync() => fake.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // R-4, R-6, R-8: Finnhub's handshake carries the token on the URL; trades map with a millisecond epoch.
    [Fact]
    public async Task ReadAsync_ShouldConnectWithTheToken_SubscribeAndDeliverTrades()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        SocketSnapshot socket = await fake.WaitForSocketAsync(
            s => s.Live.Count == 1 && s.Live[0].Subscriptions.SequenceEqual(["AAPL"]), "a socket subscribed to AAPL");

        socket.HandshakeTokens.Should().Equal(FakeFinnhubFixture.Token);

        await fake.EmitTradesAsync(new TradeSeed("AAPL", 231.47m, 100m, Epoch, ["1", "12"]));

        (await tap.NextAsync()).Should().Be(
            new FinnhubTrade("AAPL", 231.47m, 100m, DateTimeOffset.FromUnixTimeMilliseconds(Epoch), ["1", "12"]));
    }

    // R-4: one frame can carry several prints; each is yielded, in order.
    [Fact]
    public async Task ReadAsync_ShouldYieldEveryTradeInAFrame_InOrder()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);
        await stream.SubscribeAsync("BINANCE:BTCUSDT", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Count == 2, "two subscriptions");

        await fake.EmitTradesAsync(
            new TradeSeed("AAPL", 231.47m, 100m, Epoch),
            new TradeSeed("BINANCE:BTCUSDT", 97123.45m, 0.0125m, Epoch + 1),
            new TradeSeed("AAPL", 231.48m, 5m, Epoch + 2));

        FinnhubTrade[] trades = [await tap.NextAsync(), await tap.NextAsync(), await tap.NextAsync()];
        trades.Select(t => (t.Symbol, t.Price, t.Volume)).Should().Equal(
            ("AAPL", 231.47m, 100m), ("BINANCE:BTCUSDT", 97123.45m, 0.0125m), ("AAPL", 231.48m, 5m));
    }

    // R-4: Finnhub interleaves pings and error frames with data. Neither ends a working stream.
    [Fact]
    public async Task ReadAsync_ShouldKeepReading_PastPingErrorAndUnreadableFrames()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Contains("SPY"), "a socket subscribed to SPY");

        await fake.EmitRawAsync("""{"type":"ping"}""");
        await fake.EmitRawAsync("""{"type":"error","msg":"Subscribing to too many symbols"}""");
        await fake.EmitRawAsync("not json at all");
        await fake.EmitTradesAsync(new TradeSeed("SPY", 601.15m, 300m, Epoch));

        (await tap.NextAsync()).Symbol.Should().Be("SPY");
        (await fake.SocketAsync()).ConnectionsOpened.Should().Be(1, "none of those frames is a reason to reconnect");
    }

    // R-4: a symbol subscribed while the stream is open is sent at once, not on the next reconnect.
    [Fact]
    public async Task SubscribeAsync_ShouldReachTheServer_WhileTheStreamIsOpen()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Contains("AAPL"), "a socket subscribed to AAPL");

        await stream.SubscribeAsync("SPY", CancellationToken.None);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Contains("SPY"), "SPY on the open socket");

        await fake.EmitTradesAsync(new TradeSeed("SPY", 601.15m, 300m, Epoch));
        (await tap.NextAsync()).Symbol.Should().Be("SPY");
    }

    // R-4: unsubscribe reaches the server, which then stops sending that symbol.
    [Fact]
    public async Task UnsubscribeAsync_ShouldStopTheSymbol_AtTheServer()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Count == 2, "two subscriptions");

        await stream.UnsubscribeAsync("SPY", CancellationToken.None);
        SocketSnapshot socket = await fake.WaitForSocketAsync(
            s => s.Live.Count == 1 && s.Live[0].Subscriptions.SequenceEqual(["AAPL"]), "SPY unsubscribed at the server");

        socket.Frames.Should().ContainMatch("*:unsubscribe:SPY");
        stream.Subscribed.Should().BeEquivalentTo(["AAPL"]);

        await fake.EmitTradesAsync(new TradeSeed("SPY", 601.15m, 300m, Epoch));
        await fake.EmitTradesAsync(new TradeSeed("AAPL", 231.47m, 100m, Epoch + 1));
        (await tap.NextAsync()).Symbol.Should().Be("AAPL");
    }

    // R-4: the cap is enforced at the call, so the server never receives the over-cap subscribe that Finnhub would
    // accept and then silently starve.
    [Fact]
    public async Task SubscribeAsync_ShouldRefuseOverTheCap_BeforeTheServerSeesIt()
    {
        await using ServiceProvider provider = fake.BuildClient(s => s["Finnhub:MaxSubscribedSymbols"] = "2");
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        Func<Task> overCap = () => stream.SubscribeAsync("MSFT", CancellationToken.None);
        (await overCap.Should().ThrowAsync<FinnhubSubscriptionLimitException>()).Which.Cap.Should().Be(2);

        await using TradeTap tap = TradeTap.Start(stream);
        SocketSnapshot socket = await fake.WaitForSocketAsync(
            s => s.Live.Count == 1 && s.Live[0].Subscriptions.Count == 2, "the two allowed subscriptions");

        socket.Live[0].Subscriptions.Should().Equal("AAPL", "SPY");
        socket.Frames.Should().NotContainMatch("*MSFT*");
    }

    // R-4: THE reconnect obligation. The server forgets everything on a drop; the stream must reconnect and
    // re-subscribe, or it comes back healthy-looking and silent.
    [Fact]
    public async Task ReadAsync_ShouldReconnectAndResubscribe_WhenTheServerDropsTheConnection()
    {
        await using ServiceProvider provider = fake.BuildClient();
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        await using TradeTap tap = TradeTap.Start(stream);
        await fake.WaitForSocketAsync(s => s.Live.Count == 1 && s.Live[0].Subscriptions.Count == 2, "the first connection");
        await fake.EmitTradesAsync(new TradeSeed("AAPL", 231.47m, 100m, Epoch));
        (await tap.NextAsync()).Symbol.Should().Be("AAPL");

        (await fake.DropSocketsAsync()).Should().Be(1);

        SocketSnapshot socket = await fake.WaitForSocketAsync(
            s => s.ConnectionsOpened == 2 && s.Live.Count == 1 && s.Live[0].Subscriptions.SequenceEqual(["AAPL", "SPY"]),
            "a second connection holding both subscriptions");

        socket.HandshakeTokens.Should().Equal(FakeFinnhubFixture.Token, FakeFinnhubFixture.Token);

        await fake.EmitTradesAsync(new TradeSeed("SPY", 601.15m, 300m, Epoch + 1));
        (await tap.NextAsync()).Symbol.Should().Be("SPY");
    }

    // R-8: a token Finnhub refuses fails the handshake. The stream says so and keeps trying, never opens a socket
    // that looks healthy, and keeps the token out of the reason it reports.
    [Fact]
    public async Task ReadAsync_ShouldReportReconnecting_WithARedactedReason_WhenTheHandshakeRefusesTheToken()
    {
        const string WrongToken = "wrong-placeholder-token";
        await using ServiceProvider provider = fake.BuildClient(s => s["Finnhub:ApiKey"] = WrongToken);
        IFinnhubQuoteStream stream = provider.GetRequiredService<IFinnhubQuoteStream>();
        await stream.SubscribeAsync("AAPL", CancellationToken.None);

        TaskCompletionSource<FinnhubConnectionStatusChangedEventArgs> reconnecting =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.ConnectionStatusChanged += (_, change) =>
        {
            if (change.Status == FinnhubConnectionStatus.Reconnecting)
            {
                reconnecting.TrySetResult(change);
            }
        };

        await using TradeTap tap = TradeTap.Start(stream);
        FinnhubConnectionStatusChangedEventArgs change = await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(15));

        change.ConsecutiveFailures.Should().BeGreaterThan(0);
        change.Reason.Should().NotBeNullOrWhiteSpace().And.NotContain(WrongToken);

        SocketSnapshot socket = await fake.WaitForSocketAsync(
            s => s.HandshakeTokens.Count >= 2, "a refused handshake followed by a retry");
        socket.HandshakeTokens.Should().OnlyContain(token => token == WrongToken);
        socket.ConnectionsOpened.Should().Be(0);
        socket.Live.Should().BeEmpty();
    }
}
