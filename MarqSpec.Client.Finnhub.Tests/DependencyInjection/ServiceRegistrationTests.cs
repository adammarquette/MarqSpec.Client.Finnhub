using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests.DependencyInjection;

/// <summary>
/// What <see cref="ServiceCollectionExtensions.AddFinnhubClient"/> registers, and the lifetimes it gives them.
/// </summary>
/// <remarks>
/// In the environment collection because these resolve the API key, and the environment wins over configuration:
/// a <c>FINNHUB_API_KEY</c> or <c>Finnhub__ApiKey</c> left in the process (by the shell, or by another test) would
/// override the configured key. Each test starts and ends with both cleared.
/// </remarks>
[Collection(EnvironmentCollection.Name)]
public sealed class ServiceRegistrationTests : IDisposable
{
    public ServiceRegistrationTests() => ClearEnvironment();

    public void Dispose() => ClearEnvironment();

    private static void ClearEnvironment()
    {
        Environment.SetEnvironmentVariable(FinnhubOptions.ApiKeyEnvironmentVariable, null);
        Environment.SetEnvironmentVariable("Finnhub__ApiKey", null);
    }

    private static IConfiguration Configuration(string? apiKey = "token-not-a-secret") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Finnhub:ApiKey"] = apiKey,
                ["Finnhub:BaseUrl"] = "https://finnhub.test/api/v1",
                ["Finnhub:WebsocketUrl"] = "wss://stream.test",
                ["Finnhub:MaxSubscribedSymbols"] = "7",
            })
            .Build();

    private static ServiceProvider BuildProvider(string? apiKey = "token-not-a-secret") =>
        new ServiceCollection().AddFinnhubClient(Configuration(apiKey)).BuildServiceProvider();

    [Fact]
    public void AddFinnhubClient_ShouldResolveEveryClient_WhenTheKeyIsConfigured()
    {
        using ServiceProvider provider = BuildProvider();

        provider.GetRequiredService<IFinnhubNewsClient>().Should().BeOfType<FinnhubNewsClient>();
        provider.GetRequiredService<IFinnhubMarketDataClient>().Should().BeOfType<FinnhubMarketDataClient>();
        provider.GetRequiredService<IFinnhubQuoteStream>().Should().BeOfType<FinnhubQuoteStream>();
    }

    [Fact]
    public void AddFinnhubClient_ShouldBindTheFinnhubSection_WhenItIsPresent()
    {
        using ServiceProvider provider = BuildProvider();

        FinnhubOptions options = provider.GetRequiredService<IOptions<FinnhubOptions>>().Value;

        options.ApiKey.Should().Be("token-not-a-secret");
        options.BaseUrl.Should().Be("https://finnhub.test/api/v1");
        options.WebsocketUrl.Should().Be("wss://stream.test");
        options.MaxSubscribedSymbols.Should().Be(7);
    }

    [Fact]
    public void AddFinnhubClient_ShouldRegisterTheQuoteStreamAsSingleton_WhenCalled()
    {
        // One websocket per host. A scoped or transient stream would open a connection per consumer and spend the
        // free tier's connection and symbol budget several times over.
        ServiceCollection services = new();
        services.AddFinnhubClient(Configuration());

        services.Should().ContainSingle(d => d.ServiceType == typeof(IFinnhubQuoteStream))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    [Fact]
    public void GetRequiredService_ShouldReturnTheSameQuoteStream_WhenResolvedFromDifferentScopes()
    {
        using ServiceProvider provider = BuildProvider();
        using IServiceScope first = provider.CreateScope();
        using IServiceScope second = provider.CreateScope();

        IFinnhubQuoteStream fromFirst = first.ServiceProvider.GetRequiredService<IFinnhubQuoteStream>();
        IFinnhubQuoteStream fromSecond = second.ServiceProvider.GetRequiredService<IFinnhubQuoteStream>();

        fromSecond.Should().BeSameAs(fromFirst);
    }

    [Fact]
    public void AddFinnhubClient_ShouldRegisterOneQuoteStream_WhenCalledTwice()
    {
        ServiceCollection services = new();
        services.AddFinnhubClient(Configuration());
        services.AddFinnhubClient(Configuration());

        services.Should().ContainSingle(d => d.ServiceType == typeof(IFinnhubQuoteStream));
        services.Should().ContainSingle(d => d.ServiceType == typeof(IValidateOptions<FinnhubOptions>));
    }

    [Fact]
    public void AddFinnhubClient_ShouldHandTheStreamTheHostsTimeProvider_WhenOneIsRegistered()
    {
        // gh#33: the stream's backoff and close timeout run on this clock, so a host's test or virtual clock must
        // reach it rather than being silently replaced by the system clock.
        TimeProvider hostClock = new HostClock();
        using ServiceProvider provider = new ServiceCollection()
            .AddSingleton(hostClock)
            .AddFinnhubClient(Configuration())
            .BuildServiceProvider();

        FinnhubQuoteStream stream = (FinnhubQuoteStream)provider.GetRequiredService<IFinnhubQuoteStream>();

        stream.TimeProvider.Should().BeSameAs(hostClock);
    }

    [Fact]
    public void AddFinnhubClient_ShouldUseTheSystemClock_AndRegisterNone_WhenTheHostHasNoTimeProvider()
    {
        ServiceCollection services = new();
        services.AddFinnhubClient(Configuration());
        using ServiceProvider provider = services.BuildServiceProvider();

        FinnhubQuoteStream stream = (FinnhubQuoteStream)provider.GetRequiredService<IFinnhubQuoteStream>();

        stream.TimeProvider.Should().BeSameAs(TimeProvider.System);
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(TimeProvider));
    }

    [Fact]
    public void AddFinnhubClient_ShouldBuildTransportsWithTheConfiguredMessageCapAndCloseTimeout()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddConfiguration(Configuration())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Finnhub:WebSocketOptions:MaxMessageSize"] = "4096",
                ["Finnhub:WebSocketOptions:CloseTimeout"] = "00:00:02",
            })
            .Build();
        using ServiceProvider provider = new ServiceCollection().AddFinnhubClient(configuration).BuildServiceProvider();
        FinnhubQuoteStream stream = (FinnhubQuoteStream)provider.GetRequiredService<IFinnhubQuoteStream>();

        using IFinnhubWebSocket transport = stream.SocketFactory();

        ClientWebSocketTransport built = transport.Should().BeOfType<ClientWebSocketTransport>().Subject;
        built.MaxMessageSize.Should().Be(4096);
        built.CloseTimeout.Should().Be(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void AddFinnhubClient_ShouldKeepTheTransportSettingsItStartedWith_WhenTheOptionsChangeAfterwards()
    {
        // The settings were validated at start. A later edit to the live options object, even an invalid one, must not
        // reach a reconnect: a transport that throws there ends ReadAsync instead of reconnecting.
        using ServiceProvider provider = BuildProvider();
        FinnhubQuoteStream stream = (FinnhubQuoteStream)provider.GetRequiredService<IFinnhubQuoteStream>();
        WebSocketOptions live = provider.GetRequiredService<IOptions<FinnhubOptions>>().Value.WebSocketOptions;
        int startedWith = live.MaxMessageSize;
        live.MaxMessageSize = 0;
        live.CloseTimeout = TimeSpan.Zero;

        using IFinnhubWebSocket transport = stream.SocketFactory();

        ClientWebSocketTransport built = transport.Should().BeOfType<ClientWebSocketTransport>().Subject;
        built.MaxMessageSize.Should().Be(startedWith);
        built.CloseTimeout.Should().Be(new WebSocketOptions().CloseTimeout);
    }

    [Fact]
    public void StartupValidation_ShouldFailNamingTheVariable_WhenNoKeyIsConfigured()
    {
        // ValidateOnStart: the host runs IStartupValidator before it starts, so a missing key stops start-up
        // rather than surfacing on the first news or quote call.
        using ServiceProvider provider = BuildProvider(apiKey: null);

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*FINNHUB_API_KEY*");
    }

    [Fact]
    public void StartupValidation_ShouldFailNamingBothValues_WhenMaxDelayLeavesNoRoomForARetry()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddConfiguration(Configuration())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Finnhub:RetryOptions:MaxDelay"] = "00:00:25",
            })
            .Build();
        using ServiceProvider provider = new ServiceCollection().AddFinnhubClient(configuration).BuildServiceProvider();

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*MaxDelay (00:00:25)*TotalTimeout (00:00:30)*");
    }

    [Fact]
    public void GetRequiredService_ShouldThrowOptionsValidationException_WhenNoKeyIsConfigured()
    {
        // A host that skips start-up validation still fails at resolution, with the validator's error rather than
        // the constructor's: the constructors document both.
        using ServiceProvider provider = BuildProvider(apiKey: null);

        Action act = () => provider.GetRequiredService<IFinnhubNewsClient>();

        act.Should().Throw<OptionsValidationException>().WithMessage("*FINNHUB_API_KEY*");
    }

    [Fact]
    public void StartupValidation_ShouldPass_WhenTheKeyIsConfigured()
    {
        using ServiceProvider provider = BuildProvider();

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().NotThrow();
    }

    [Fact]
    public void AddFinnhubClient_ShouldThrow_WhenTheConfigurationIsNull()
    {
        Action act = () => new ServiceCollection().AddFinnhubClient(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>A clock of the host's own, told apart from <see cref="TimeProvider.System"/> by identity.</summary>
    private sealed class HostClock : TimeProvider
    {
    }
}
