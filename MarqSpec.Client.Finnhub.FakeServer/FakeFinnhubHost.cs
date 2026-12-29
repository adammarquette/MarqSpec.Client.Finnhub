using MarqSpec.Client.Finnhub.FakeServer.Endpoints;
using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.FakeServer.Streaming;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MarqSpec.Client.Finnhub.FakeServer;

/// <summary>
/// Builds the fake Finnhub server: the news and quote REST endpoints, the trade websocket, and a <c>/_control</c>
/// surface the tests drive it with. Factored out of <c>Program</c> so the integration tests can host it on a real
/// Kestrel port in-process.
/// </summary>
/// <remarks>
/// Real Kestrel, not <c>TestServer</c>: the trade stream's client is a real <c>ClientWebSocket</c>, and only a real
/// socket exercises its framing, its handshake and what it does when the connection drops.
/// </remarks>
public static class FakeFinnhubHost
{
    /// <summary>Builds a configured, unstarted application.</summary>
    /// <param name="args">Host arguments; pass <c>[]</c> when hosting in-process.</param>
    /// <param name="urls">Addresses to listen on. Use <c>http://127.0.0.1:0</c> for an ephemeral port.</param>
    public static WebApplication Build(string[] args, string? urls = null)
    {
        var builder = WebApplication.CreateBuilder(args);

        if (!string.IsNullOrWhiteSpace(urls))
        {
            builder.WebHost.UseUrls(urls);
        }

        // Kestrel's per-request logging would drown a test log; warnings still show.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton<FakeFinnhubState>();
        builder.Services.AddSingleton<TradeSocketHub>();

        var app = builder.Build();

        app.UseWebSockets();

        // Token check, request recording and fault injection wrap every /api route.
        app.UseMiddleware<RestMiddleware>();

        app.MapRestEndpoints();
        app.MapControlEndpoints();

        // Finnhub's stream lives at the root of its host (wss://ws.finnhub.io?token=...), so the fake's does too.
        app.Map("/", (Microsoft.AspNetCore.Http.HttpContext context, TradeSocketHub hub) => hub.AcceptAsync(context));

        return app;
    }
}
