using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.DependencyInjection;

/// <summary>
/// Extension methods for registering the Finnhub clients in an <see cref="IServiceCollection"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Finnhub news and market-data REST clients and the websocket trade stream.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <param name="configuration">The configuration holding the <see cref="FinnhubOptions.SectionName"/> section.</param>
    /// <returns>The <see cref="IServiceCollection"/> so that additional calls can be chained.</returns>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description><see cref="FinnhubOptions"/> binds from the <c>Finnhub</c> section. The API key is then
    /// taken from <c>FINNHUB_API_KEY</c>, else <c>Finnhub__ApiKey</c>, else whatever the section bound.</description></item>
    /// <item><description>The options are validated when the host starts (<c>ValidateOnStart</c>), so a missing key
    /// fails the host instead of the first call. Without a host, it fails on first resolution.</description></item>
    /// <item><description><see cref="IFinnhubNewsClient"/> and <see cref="IFinnhubMarketDataClient"/> are typed
    /// <see cref="HttpClient"/> clients; the host keeps control of handlers and timeouts through
    /// <c>IHttpClientFactory</c>. Each sits behind the standard resilience handler, which retries transient
    /// failures (transport faults, timeouts, 408, 429, 5xx) per <see cref="RetryOptions"/> and honours
    /// <c>Retry-After</c> (ADR-0005).</description></item>
    /// <item><description><see cref="IFinnhubQuoteStream"/> is a <b>singleton</b>: one websocket per host, read by
    /// one consumer that fans trades out. Its backoff and close timeout run on the host's registered
    /// <see cref="TimeProvider"/> when there is one, else on <see cref="TimeProvider.System"/>; none is registered
    /// here.</description></item>
    /// </list>
    /// </remarks>
    public static IServiceCollection AddFinnhubClient(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<FinnhubOptions>()
            .Configure(options =>
            {
                configuration.GetSection(FinnhubOptions.SectionName).Bind(options);
                options.ApiKey = ResolveApiKey(options.ApiKey);
            })
            .ValidateOnStart();

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<FinnhubOptions>, FinnhubOptionsValidator>());

        services.AddHttpClient<IFinnhubNewsClient, FinnhubNewsClient>().AddFinnhubResilience();
        services.AddHttpClient<IFinnhubMarketDataClient, FinnhubMarketDataClient>().AddFinnhubResilience();

        services.TryAddSingleton<IFinnhubQuoteStream>(sp =>
        {
            IOptions<FinnhubOptions> options = sp.GetRequiredService<IOptions<FinnhubOptions>>();
            // A snapshot of the settings validated at start: a later edit to the live options object, even an
            // invalid one, must not reach a reconnect, where a throwing transport would end the read.
            WebSocketOptions live = options.Value.WebSocketOptions;
            WebSocketOptions socketOptions = new()
            {
                MaxMessageSize = live.MaxMessageSize,
                CloseTimeout = live.CloseTimeout,
            };
            return new FinnhubQuoteStream(
                () => new ClientWebSocketTransport(socketOptions),
                options,
                sp.GetRequiredService<ILogger<FinnhubQuoteStream>>(),
                sp.GetService<TimeProvider>());
        });

        return services;
    }

    /// <summary>
    /// Resolves the API key from the environment, falling back to whatever configuration bound.
    /// </summary>
    /// <remarks>
    /// Both environment conventions are read directly, as ProjectX does, because <see cref="AddFinnhubClient"/>
    /// accepts an arbitrary <see cref="IConfiguration"/>: one built without an environment-variable provider would
    /// never see either. The flat <c>FINNHUB_API_KEY</c> wins when both are set.
    /// </remarks>
    private static string ResolveApiKey(string boundValue)
    {
        string? flat = Environment.GetEnvironmentVariable(FinnhubOptions.ApiKeyEnvironmentVariable);
        if (!string.IsNullOrEmpty(flat))
        {
            return flat;
        }

        string? sectionScoped = Environment.GetEnvironmentVariable($"{FinnhubOptions.SectionName}__ApiKey");
        return string.IsNullOrEmpty(sectionScoped) ? boundValue : sectionScoped;
    }
}
