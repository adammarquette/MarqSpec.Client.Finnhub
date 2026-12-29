using System.Globalization;
using MarqSpec.Client.Finnhub.FakeServer.State;
using Microsoft.AspNetCore.Http;

namespace MarqSpec.Client.Finnhub.FakeServer.Endpoints;

/// <summary>
/// Wraps every <c>/api</c> route: records the request as it arrived, then applies an armed fault, then checks the
/// token the way Finnhub does.
/// </summary>
/// <remarks>
/// Recording comes first, so a test asserts what actually reached the wire, and a faulted request still counts.
/// </remarks>
public sealed class RestMiddleware(RequestDelegate next)
{
    /// <summary>Handles one request.</summary>
    public async Task InvokeAsync(HttpContext context, FakeFinnhubState state)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        string? token = context.Request.Headers["X-Finnhub-Token"];
        state.Record(new RecordedRequest(path, context.Request.QueryString.Value ?? string.Empty, token));

        if (state.FaultFor(path) is { } fault)
        {
            if (fault.DelayMilliseconds is { } delay)
            {
                await Task.Delay(delay, context.RequestAborted);
            }

            if (fault.Status is { } status)
            {
                context.Response.StatusCode = status;
                if (fault.RetryAfterSeconds is { } retryAfter)
                {
                    context.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
                }

                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(fault.Body ?? """{"error":"Injected fault."}""", context.RequestAborted);
                return;
            }
        }

        // Finnhub rejects a missing or wrong key with 401. The fake accepts the header only: a token that arrives
        // on the query string is recorded above, and still refused here.
        if (!string.Equals(token, FakeFinnhubState.AcceptedToken, StringComparison.Ordinal))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{"error":"Invalid API key."}""", context.RequestAborted);
            return;
        }

        await next(context);
    }
}
