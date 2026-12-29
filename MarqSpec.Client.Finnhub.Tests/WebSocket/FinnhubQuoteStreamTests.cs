using System.Collections.Concurrent;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.Exceptions;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests.WebSocket;

/// <summary>
/// The websocket trade feed (gh#495). Two behaviours carry the weight, and both are silent when wrong: an
/// <b>over-cap subscribe</b> that Finnhub accepts and never delivers, and a <b>reconnect that comes back
/// subscribed to nothing</b> — a healthy-looking socket on a running process, delivering no data.
/// </summary>
public class FinnhubQuoteStreamTests
{
    private static IOptions<FinnhubOptions> Options(int cap = 50) =>
        TestOptions.Create(
            new FinnhubOptions
            {
                ApiKey = "token-not-a-secret",
                WebsocketUrl = "wss://stream.invalid",
                MaxSubscribedSymbols = cap,
                WebSocketOptions = new WebSocketOptions
                {
                    InitialReconnectDelay = TimeSpan.FromMilliseconds(1),
                    MaxReconnectDelay = TimeSpan.FromMilliseconds(4),
                },
            });

    private static FinnhubQuoteStream Stream(Func<IFinnhubWebSocket> socketFactory, IOptions<FinnhubOptions> options) =>
        new(socketFactory, options, NullLogger<FinnhubQuoteStream>.Instance);

    // --- The free-tier cap, refused at the call ---

    [Fact]
    public async Task SubscribeAsync_ShouldThrowNamingTheCap_WhenItWouldBeExceeded()
    {
        // Finnhub does NOT error on an over-cap subscribe: it accepts the frame and silently sends nothing for
        // that symbol. Passing it through would make a configuration mistake indistinguishable from a quiet
        // market, discovered only by noticing absent data.
        using FinnhubQuoteStream stream = Stream(() => new FakeQuoteSocket(), Options(cap: 2));
        await stream.SubscribeAsync("SPY", CancellationToken.None);
        await stream.SubscribeAsync("QQQ", CancellationToken.None);

        FinnhubSubscriptionLimitException error = await Assert.ThrowsAsync<FinnhubSubscriptionLimitException>(
            () => stream.SubscribeAsync("IWM", CancellationToken.None));

        Assert.Equal(2, error.Cap);
        Assert.Equal("IWM", error.Symbol);
        Assert.Contains("2", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SubscribeAsync_ShouldNotSpendCap_WhenTheSymbolIsAlreadySubscribed()
    {
        // Re-subscribing an existing symbol must be a no-op rather than a cap consumer -- a caller with its own
        // retry loop would otherwise exhaust the cap on symbols it already holds.
        using FinnhubQuoteStream stream = Stream(() => new FakeQuoteSocket(), Options(cap: 1));
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        await stream.SubscribeAsync("SPY", CancellationToken.None);

        Assert.Single(stream.Subscribed);
    }

    [Fact]
    public async Task UnsubscribeAsync_ShouldReturnCap_SoTheSlotIsReusable()
    {
        using FinnhubQuoteStream stream = Stream(() => new FakeQuoteSocket(), Options(cap: 1));
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        await stream.UnsubscribeAsync("SPY", CancellationToken.None);
        await stream.SubscribeAsync("QQQ", CancellationToken.None);

        Assert.Equal(["QQQ"], stream.Subscribed);
    }

    // --- The reconnect obligation ---

    [Fact]
    public async Task ReadAsync_ShouldResubscribeEverySymbol_WhenTheSocketDropsAndReconnects()
    {
        // THE guard. The server knows nothing about what we wanted before the drop, so the subscription set has to
        // live on the client and be replayed. A reconnect that comes back subscribed to nothing is invisible from
        // outside: the process is up, the socket is open, and no tick ever arrives.
        ConcurrentQueue<FakeQuoteSocket> sockets = new();
        FakeQuoteSocket First() => new(closeAfterFrames: 1, frames: [Trade("SPY", 500.25m)]);
        FakeQuoteSocket Second() => new(closeAfterFrames: 1, frames: [Trade("SPY", 500.50m)]);

        bool first = true;
        using FinnhubQuoteStream stream = Stream(
            () =>
            {
                FakeQuoteSocket socket = first ? First() : Second();
                first = false;
                sockets.Enqueue(socket);
                return socket;
            },
            Options());

        await stream.SubscribeAsync("SPY", CancellationToken.None);
        await stream.SubscribeAsync("QQQ", CancellationToken.None);

        using CancellationTokenSource stop = new();
        List<FinnhubTrade> seen = [];
        await foreach (FinnhubTrade trade in stream.ReadAsync(stop.Token))
        {
            seen.Add(trade);
            if (seen.Count == 2)
            {
                await stop.CancelAsync();
            }
        }

        // Two sockets were built -- the drop forced a reconnect -- and BOTH received a subscribe for BOTH symbols.
        FakeQuoteSocket[] built = [.. sockets];
        Assert.Equal(2, built.Length);
        Assert.All(built, socket =>
        {
            Assert.Contains(socket.Sent, frame => frame.Contains("\"symbol\":\"SPY\"", StringComparison.Ordinal));
            Assert.Contains(socket.Sent, frame => frame.Contains("\"symbol\":\"QQQ\"", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task ReadAsync_ShouldKeepStreaming_WhenAFrameCannotBeParsed()
    {
        // Finnhub interleaves ping and error frames with data. A frame we cannot read must not tear down a working
        // stream -- that would turn a cosmetic wire event into an outage.
        using FinnhubQuoteStream stream = Stream(
            () => new FakeQuoteSocket(closeAfterFrames: 2, frames: ["{not json", Trade("SPY", 501m)]),
            Options());
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        using CancellationTokenSource stop = new();
        List<FinnhubTrade> seen = [];
        await foreach (FinnhubTrade trade in stream.ReadAsync(stop.Token))
        {
            seen.Add(trade);
            await stop.CancelAsync();
        }

        Assert.Single(seen);
        Assert.Equal(501m, seen[0].Price);
    }

    // --- Trade conditions (gh#34): Finnhub's `c` codes ride along with each print ---

    [Fact]
    public async Task ReadAsync_ShouldCarryTheTradeConditions_WhenFinnhubSendsThem()
    {
        FinnhubTrade trade = await FirstTrade(
            """{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000,"c":["1","12"]}]}""");

        Assert.Equal(["1", "12"], trade.Conditions);
    }

    [Theory]
    [InlineData("""{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000}]}""")]
    [InlineData("""{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000,"c":null}]}""")]
    [InlineData("""{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000,"c":[]}]}""")]
    public async Task ReadAsync_ShouldYieldNoConditions_WhenFinnhubSendsNone(string frame)
    {
        FinnhubTrade trade = await FirstTrade(frame);

        Assert.Empty(trade.Conditions);
        Assert.Equal(501m, trade.Price);
    }

    [Fact]
    public async Task ReadAsync_ShouldKeepTheTrade_WhenAConditionCodeArrivesAsANumber()
    {
        // The codes are documented as a list of strings. A feed that sends a bare number must not cost the print:
        // dropping a whole frame over an annotation would lose the price with it.
        FinnhubTrade trade = await FirstTrade(
            """{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000,"c":[1,"12",true]}]}""");

        Assert.Equal(["1", "12"], trade.Conditions);
        Assert.Equal(501m, trade.Price);
    }

    [Fact]
    public async Task ReadAsync_ShouldSkipAnEmptyConditionCode_AndKeepTheRest()
    {
        // An empty string is no code: carrying it would hand the consumer a condition it cannot look up.
        FinnhubTrade trade = await FirstTrade(
            """{"type":"trade","data":[{"s":"SPY","p":501,"v":10,"t":1767225600000,"c":["","12"]}]}""");

        Assert.Equal(["12"], trade.Conditions);
    }

    private static async Task<FinnhubTrade> FirstTrade(string frame)
    {
        using FinnhubQuoteStream stream = Stream(
            () => new FakeQuoteSocket(closeAfterFrames: 1, frames: [frame]), Options());
        await stream.SubscribeAsync("SPY", CancellationToken.None);

        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        await foreach (FinnhubTrade trade in stream.ReadAsync(stop.Token))
        {
            return trade;
        }

        throw new InvalidOperationException("The stream ended without a trade.");
    }

    [Fact]
    public void Constructor_ShouldRefuse_WhenNoTokenIsConfigured()
    {
        IOptions<FinnhubOptions> keyless = TestOptions.Create(new FinnhubOptions { ApiKey = string.Empty });

        Assert.Throws<InvalidOperationException>(() => Stream(() => new FakeQuoteSocket(), keyless));
    }

    private static string Trade(string symbol, decimal price) =>
        $$"""{"type":"trade","data":[{"s":"{{symbol}}","p":{{price}},"v":10,"t":1767225600000}]}""";
}
