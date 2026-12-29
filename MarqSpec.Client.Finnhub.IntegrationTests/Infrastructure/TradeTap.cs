using System.Threading.Channels;
using MarqSpec.Client.Finnhub.Api.Models;
using MarqSpec.Client.Finnhub.WebSocket;

namespace MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;

/// <summary>
/// Runs <see cref="IFinnhubQuoteStream.ReadAsync"/> in the background and buffers what it yields, so a test can
/// drive the server and then ask for the next trade with a timeout.
/// </summary>
internal sealed class TradeTap : IAsyncDisposable
{
    private readonly Channel<FinnhubTrade> _trades = Channel.CreateUnbounded<FinnhubTrade>();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    private TradeTap(IFinnhubQuoteStream stream)
    {
        _pump = Task.Run(() => PumpAsync(stream));
    }

    /// <summary>Starts reading.</summary>
    public static TradeTap Start(IFinnhubQuoteStream stream) => new(stream);

    /// <summary>The next trade, or a <see cref="TimeoutException"/> naming what never arrived.</summary>
    public async Task<FinnhubTrade> NextAsync(TimeSpan? timeout = null)
    {
        using CancellationTokenSource wait = new(timeout ?? TimeSpan.FromSeconds(15));
        try
        {
            return await _trades.Reader.ReadAsync(wait.Token);
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            throw new TimeoutException("No trade arrived from the stream in time.");
        }
        catch (ChannelClosedException ex)
        {
            throw new InvalidOperationException("The stream ended instead of yielding a trade.", ex.InnerException ?? ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await Task.WhenAny(_pump, Task.Delay(TimeSpan.FromSeconds(10)));
        _stop.Dispose();
    }

    private async Task PumpAsync(IFinnhubQuoteStream stream)
    {
        try
        {
            await foreach (FinnhubTrade trade in stream.ReadAsync(_stop.Token))
            {
                _trades.Writer.TryWrite(trade);
            }

            _trades.Writer.TryComplete();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            _trades.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            _trades.Writer.TryComplete(ex);
        }
    }
}
