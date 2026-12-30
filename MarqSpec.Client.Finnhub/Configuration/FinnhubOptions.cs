namespace MarqSpec.Client.Finnhub.Configuration;

/// <summary>
/// Configuration for the Finnhub clients — the news REST surface, the market-data REST surface, and the websocket
/// trade feed. Bound from the <see cref="SectionName"/> configuration section; the API token is supplied by the
/// host's configuration or environment and is never hard-coded here.
/// </summary>
public sealed class FinnhubOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Finnhub";

    /// <summary>The flat environment variable the API token is read from, ahead of configuration.</summary>
    public const string ApiKeyEnvironmentVariable = "FINNHUB_API_KEY";

    /// <summary>
    /// The Finnhub API token. Required; sent as the <c>X-Finnhub-Token</c> header on REST calls, never in a REST URL.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>The API base address. Overridable for testing; defaults to Finnhub's v1 REST base.</summary>
    public string BaseUrl { get; set; } = "https://finnhub.io/api/v1";

    /// <summary>The websocket endpoint. Overridable for testing; defaults to Finnhub's v1 stream.</summary>
    public string WebsocketUrl { get; set; } = "wss://ws.finnhub.io";

    /// <summary>
    /// How many symbols may be subscribed at once.
    /// </summary>
    /// <remarks>
    /// Finnhub's free tier caps simultaneous subscriptions and <b>silently ignores the excess</b> — an over-cap
    /// subscribe is accepted and then never delivers a tick. The client refuses past this instead, so the mistake
    /// surfaces at the call rather than as data that quietly never arrives.
    /// </remarks>
    public int MaxSubscribedSymbols { get; set; } = 50;

    /// <summary>How the REST clients retry transient failures. Bound from <c>Finnhub:RetryOptions</c>.</summary>
    public RetryOptions RetryOptions { get; set; } = new();

    /// <summary>
    /// How the trade stream backs off between reconnects and how long a graceful close may take. Bound from
    /// <c>Finnhub:WebSocketOptions</c>.
    /// </summary>
    public WebSocketOptions WebSocketOptions { get; set; } = new();

    /// <summary>
    /// Validates the configuration.
    /// </summary>
    /// <exception cref="InvalidOperationException">A required value is missing or malformed. The message names
    /// every problem found, not only the first.</exception>
    public void Validate()
    {
        IReadOnlyList<string> errors = GetValidationErrors();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }
    }

    /// <summary>
    /// Collects every validation failure. Shared by <see cref="Validate"/> and the options validator that runs on
    /// host start, so both report the same messages.
    /// </summary>
    internal IReadOnlyList<string> GetValidationErrors()
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            errors.Add(
                $"Finnhub API key is required. Configure it via the {ApiKeyEnvironmentVariable} environment variable, "
                + $"{SectionName}__ApiKey, user secrets, or the {SectionName} configuration section.");
        }

        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri? baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add($"Finnhub {nameof(BaseUrl)} must be an absolute http(s) URL.");
        }

        if (!Uri.TryCreate(WebsocketUrl, UriKind.Absolute, out Uri? socketUri)
            || (socketUri.Scheme != Uri.UriSchemeWss && socketUri.Scheme != Uri.UriSchemeWs))
        {
            errors.Add($"Finnhub {nameof(WebsocketUrl)} must be an absolute ws(s) URL.");
        }

        if (MaxSubscribedSymbols < 1)
        {
            errors.Add($"Finnhub {nameof(MaxSubscribedSymbols)} must be at least 1.");
        }

        if (RetryOptions is null)
        {
            errors.Add($"Finnhub {nameof(RetryOptions)} is required.");
        }
        else
        {
            if (RetryOptions.MaxRetries is < 1 or > 10)
            {
                errors.Add($"Finnhub {nameof(RetryOptions)}.{nameof(RetryOptions.MaxRetries)} must be from 1 to 10.");
            }

            if (RetryOptions.InitialDelay <= TimeSpan.Zero)
            {
                errors.Add($"Finnhub {nameof(RetryOptions)}.{nameof(RetryOptions.InitialDelay)} must be positive.");
            }

            if (RetryOptions.MaxDelay < RetryOptions.InitialDelay)
            {
                errors.Add(
                    $"Finnhub {nameof(RetryOptions)}.{nameof(RetryOptions.MaxDelay)} must be at least "
                    + $"{nameof(RetryOptions.InitialDelay)}.");
            }

            if (!RetryAtTheLongestWaitFits(RetryOptions))
            {
                errors.Add(
                    $"Finnhub {nameof(RetryOptions)}.{nameof(RetryOptions.MaxDelay)} ({RetryOptions.MaxDelay}) plus "
                    + $"the {Configuration.RetryOptions.AttemptTimeout.TotalSeconds:0}-second attempt timeout must be "
                    + $"less than {nameof(RetryOptions)}.{nameof(RetryOptions.TotalTimeout)} "
                    + $"({RetryOptions.TotalTimeout}), so that a retry at the longest wait fits. Lower "
                    + $"{nameof(RetryOptions.MaxDelay)} or raise {nameof(RetryOptions.TotalTimeout)}.");
            }

            if (RetryOptions.TotalTimeout > Configuration.RetryOptions.MaxTotalTimeout)
            {
                errors.Add(
                    $"Finnhub {nameof(RetryOptions)}.{nameof(RetryOptions.TotalTimeout)} ({RetryOptions.TotalTimeout}) "
                    + "must be at most one day, the resilience pipeline's limit.");
            }
        }

        if (WebSocketOptions is null)
        {
            errors.Add($"Finnhub {nameof(WebSocketOptions)} is required.");
        }
        else
        {
            if (WebSocketOptions.InitialReconnectDelay <= TimeSpan.Zero)
            {
                errors.Add(
                    $"Finnhub {nameof(WebSocketOptions)}.{nameof(WebSocketOptions.InitialReconnectDelay)} must be positive.");
            }

            if (WebSocketOptions.MaxReconnectDelay < WebSocketOptions.InitialReconnectDelay)
            {
                errors.Add(
                    $"Finnhub {nameof(WebSocketOptions)}.{nameof(WebSocketOptions.MaxReconnectDelay)} must be at least "
                    + $"{nameof(WebSocketOptions.InitialReconnectDelay)}.");
            }

            if (WebSocketOptions.CloseTimeout <= TimeSpan.Zero)
            {
                errors.Add($"Finnhub {nameof(WebSocketOptions)}.{nameof(WebSocketOptions.CloseTimeout)} must be positive.");
            }

            if (WebSocketOptions.MaxMessageSize < 1)
            {
                errors.Add(
                    $"Finnhub {nameof(WebSocketOptions)}.{nameof(WebSocketOptions.MaxMessageSize)} must be positive.");
            }
        }

        return errors;
    }

    /// <summary>
    /// The start-up rule for retries (gh#31, ADR-0005): one attempt, at its full timeout, plus the longest wait must
    /// be less than the total, so a retry at the longest wait always fits. Compared by subtraction, so an extreme
    /// value reports this rule rather than overflowing. Kept in one place so the rule is easy to change.
    /// </summary>
    private static bool RetryAtTheLongestWaitFits(RetryOptions retry) =>
        retry.TotalTimeout > Configuration.RetryOptions.AttemptTimeout
        && retry.MaxDelay < retry.TotalTimeout - Configuration.RetryOptions.AttemptTimeout;
}
