namespace MarqSpec.Client.Finnhub.FakeServer.State;

/// <summary>
/// A fault armed against one REST path. It stays armed until <c>/_control/reset</c>, so a client that retries sees
/// the same answer every time: the test asserts the outcome, not how many attempts it took.
/// </summary>
/// <param name="Path">The request path it applies to, e.g. <c>/api/v1/quote</c>.</param>
/// <param name="Status">The HTTP status to answer with. Null with a delay means "slow, then answer normally".</param>
/// <param name="RetryAfterSeconds">A <c>Retry-After</c> header, in seconds, for a 429 or 503.</param>
/// <param name="DelayMilliseconds">How long to wait before answering.</param>
/// <param name="Body">The response body. Finnhub answers errors with <c>{"error":"..."}</c>.</param>
public sealed record FaultDirective(
    string Path,
    int? Status = null,
    int? RetryAfterSeconds = null,
    int? DelayMilliseconds = null,
    string? Body = null);
