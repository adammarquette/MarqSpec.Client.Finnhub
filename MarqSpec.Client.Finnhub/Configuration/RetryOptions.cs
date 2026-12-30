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
    /// One attempt (up to <see cref="AttemptTimeout"/>, 10 seconds) plus this wait must be less than
    /// <see cref="TotalTimeout"/>, so that at least one retry at the longest wait fits; start-up fails otherwise.
    /// </remarks>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest a whole call may take, every attempt and wait included; default 30 seconds, the resilience
    /// pipeline's own default, and at most one day. Past it the call fails with a timeout, however many retries are
    /// left.
    /// </summary>
    /// <remarks>
    /// Raise it to make room for a larger <see cref="MaxDelay"/>: one attempt plus <see cref="MaxDelay"/> must be
    /// less than this. It is not checked against <see cref="MaxRetries"/> times <see cref="MaxDelay"/>, which only
    /// a run of long <c>Retry-After</c> waits reaches; such a run is cut short here and reported as a timeout.
    /// </remarks>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long one attempt may take: the resilience pipeline's default, 10 seconds. Not configurable.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The longest <see cref="TotalTimeout"/> the resilience pipeline accepts: one day.</summary>
    internal static readonly TimeSpan MaxTotalTimeout = TimeSpan.FromDays(1);
}
