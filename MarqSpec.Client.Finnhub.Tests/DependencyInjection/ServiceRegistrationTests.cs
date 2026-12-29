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
    public void StartupValidation_ShouldFailNamingTheVariable_WhenNoKeyIsConfigured()
    {
        // ValidateOnStart: the host runs IStartupValidator before it starts, so a missing key stops start-up
        // rather than surfacing on the first news or quote call.
        using ServiceProvider provider = BuildProvider(apiKey: null);

        Action act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>().WithMessage("*FINNHUB_API_KEY*");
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
}
