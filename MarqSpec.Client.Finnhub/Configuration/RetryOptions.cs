namespace MarqSpec.Client.Finnhub.Configuration;

/// <summary>
/// How the REST clients retry a transient failure — a transport fault, a timed-out attempt, HTTP 408, 429 or 5xx.
/// Bound from <c>Finnhub:RetryOptions</c>.
/// </summary>
/// <remarks>
/// Every REST call this library makes is a read (<c>GET</c>), so resending one cannot do anything twice. A refusal
/// (400, 401, 403, 404) is never retried: it fails the same way every time. See ADR-0005.
/// </remarks>
public sealed class RetryOptions
{
    /// <summary>How many times a failed request is resent after the first attempt. From 1 to 10; default 3.</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>The first back-off delay, which then grows exponentially with jitter. Must be positive; default 1 second.</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest the client will wait before a retry; default 10 seconds. Caps the back-off, and decides what
    /// happens to a 429 whose <c>Retry-After</c> asks for longer: that one is not retried but surfaces at once as
    /// <see cref="Exceptions.FinnhubRateLimitException"/> carrying the wait, so the consumer chooses whether to
    /// wait or to go elsewhere.
    /// </summary>
    /// <remarks>
    /// Kept under the resilience pipeline's 30-second total timeout so that at least one retry fits inside it.
    /// </remarks>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);
}
