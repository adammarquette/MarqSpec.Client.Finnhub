using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace MarqSpec.Client.Finnhub.Tests.Http;

/// <summary>
/// A primary handler that answers each request with the next scripted step, then repeats the last one. Records
/// every request so a test can count attempts and inspect what each one carried. Like a real primary handler, it
/// sets <see cref="HttpResponseMessage.RequestMessage"/> on every response; Refit reads it when a call fails.
/// </summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Func<HttpResponseMessage>[] _steps;
    private int _calls;

    public ScriptedHandler(params Func<HttpResponseMessage>[] steps) => _steps = steps;

    public List<HttpRequestMessage> Requests { get; } = [];

    public int Calls => _calls;

    public static Func<HttpResponseMessage> Status(HttpStatusCode status, string body = "{}", TimeSpan? retryAfter = null) =>
        () =>
        {
            HttpResponseMessage response = new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (retryAfter is { } delay)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
            }

            return response;
        };

    public static Func<HttpResponseMessage> TransportFault() =>
        () => throw new HttpRequestException("connection reset (scripted)");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        int index = Math.Min(Interlocked.Increment(ref _calls) - 1, _steps.Length - 1);
        HttpResponseMessage response = _steps[index]();
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}
