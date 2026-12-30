using System.Net;
using System.Net.Http.Headers;
using MarqSpec.Client.Finnhub.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Timeout;

namespace MarqSpec.Client.Finnhub.DependencyInjection;

/// <summary>
/// The resilience pipeline in front of both REST clients (ADR-0005): the standard handler — rate limiter, total
/// timeout, retry, circuit breaker, attempt timeout — with the retry tuned from <see cref="RetryOptions"/>.
/// </summary>
/// <remarks>
/// Retrying is safe only because every REST call this library makes is a <c>GET</c>: resending a read cannot do
/// anything twice. A write endpoint added later must not inherit this pipeline without proving it tolerates a
/// replay.
/// </remarks>
internal static class FinnhubResilience
{
    /// <summary>Adds the standard resilience handler, configured from <see cref="FinnhubOptions.RetryOptions"/>.</summary>
    internal static IHttpClientBuilder AddFinnhubResilience(this IHttpClientBuilder builder)
    {
        builder.AddStandardResilienceHandler().Configure((options, services) =>
        {
            RetryOptions retry = services.GetRequiredService<IOptions<FinnhubOptions>>().Value.RetryOptions;
            TimeProvider clock = services.GetService<TimeProvider>() ?? TimeProvider.System;

            options.TotalRequestTimeout.Timeout = retry.TotalTimeout;
            options.AttemptTimeout.Timeout = RetryOptions.AttemptTimeout;
            options.Retry.MaxRetryAttempts = retry.MaxRetries;
            options.Retry.Delay = retry.InitialDelay;
            options.Retry.MaxDelay = retry.MaxDelay;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;

            // The delay generator below reads Retry-After itself, so it can also read the date form and so that
            // ShouldRetry can refuse a wait longer than MaxDelay; the built-in reading would bypass both.
            options.Retry.ShouldRetryAfterHeader = false;
            options.Retry.ShouldHandle = args =>
                ValueTask.FromResult(ShouldRetry(args.Outcome.Exception, args.Outcome.Result, retry.MaxDelay, clock));
            options.Retry.DelayGenerator = args =>
                ValueTask.FromResult(args.Outcome.Result is { } response ? RetryAfterDelay(response, clock) : null);
        });

        return builder;
    }

    /// <summary>
    /// Whether an outcome is worth another attempt: a transport fault, a timed-out attempt, or HTTP 408, 429 or 5xx
    /// — unless Finnhub's <c>Retry-After</c> asks for longer than <paramref name="maxDelay"/>, in which case the
    /// response surfaces and the consumer decides whether to wait.
    /// </summary>
    /// <param name="exception">The attempt's exception, if it threw.</param>
    /// <param name="response">The attempt's response, if one came back.</param>
    /// <param name="maxDelay">The longest <c>Retry-After</c> worth waiting for.</param>
    /// <param name="timeProvider">The clock a date-form <c>Retry-After</c> is read against; the system clock if none.</param>
    internal static bool ShouldRetry(
        Exception? exception, HttpResponseMessage? response, TimeSpan maxDelay, TimeProvider? timeProvider = null)
    {
        if (exception is not null)
        {
            return exception is HttpRequestException or TimeoutRejectedException;
        }

        if (response is null)
        {
            return false;
        }

        int status = (int)response.StatusCode;
        bool transient = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || status >= 500;

        return transient && !(RetryAfterDelay(response, timeProvider) > maxDelay);
    }

    /// <summary>The wait a response's <c>Retry-After</c> asks for, from either form; <c>null</c> when absent or past.</summary>
    internal static TimeSpan? RetryAfterDelay(HttpResponseMessage response, TimeProvider? timeProvider = null) =>
        RetryAfterDelay(response.Headers.RetryAfter, timeProvider);

    /// <summary>
    /// The wait a <c>Retry-After</c> value asks for: the delta, or the time left until the date by
    /// <paramref name="timeProvider"/> (the system clock if none).
    /// </summary>
    internal static TimeSpan? RetryAfterDelay(RetryConditionHeaderValue? retryAfter, TimeProvider? timeProvider = null)
    {
        if (retryAfter?.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            TimeSpan remaining = date - (timeProvider ?? TimeProvider.System).GetUtcNow();
            return remaining > TimeSpan.Zero ? remaining : null;
        }

        return null;
    }
}
