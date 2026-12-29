using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.FakeServer.Streaming;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace MarqSpec.Client.Finnhub.FakeServer.Endpoints;

/// <summary>
/// The <c>/_control</c> surface: how a test resets the fake, arms faults, reads what it recorded, and drives the
/// trade websocket. Not part of Finnhub's API.
/// </summary>
public static class ControlEndpoints
{
    /// <summary>Maps the control routes.</summary>
    public static IEndpointRouteBuilder MapControlEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder control = app.MapGroup("/_control");

        control.MapPost("/reset", (FakeFinnhubState state, TradeSocketHub hub) =>
        {
            state.Reset();
            hub.Reset();
            return Results.NoContent();
        });

        control.MapPost("/fault", (FaultDirective fault, FakeFinnhubState state) =>
        {
            state.Arm(fault);
            return Results.NoContent();
        });

        control.MapGet("/requests", (string path, FakeFinnhubState state) =>
            Results.Json(new { path, requests = state.RequestsTo(path) }));

        control.MapGet("/socket", (TradeSocketHub hub) => Results.Json(hub.Snapshot()));

        control.MapPost("/socket/trades", async (TradeBatch batch, TradeSocketHub hub, CancellationToken ct) =>
            Results.Json(new { delivered = await hub.SendTradesAsync(batch.Trades, ct) }));

        control.MapPost("/socket/raw", async (RawFrame frame, TradeSocketHub hub, CancellationToken ct) =>
            Results.Json(new { delivered = await hub.SendRawAsync(frame.Frame, ct) }));

        control.MapPost("/socket/drop", (TradeSocketHub hub) => Results.Json(new { dropped = hub.DropAll() }));

        return app;
    }
}

/// <summary>Trades to push to the subscribed sockets.</summary>
public sealed record TradeBatch(IReadOnlyList<TradeSeed> Trades);

/// <summary>A frame to push, verbatim, to every open socket.</summary>
public sealed record RawFrame(string Frame);
