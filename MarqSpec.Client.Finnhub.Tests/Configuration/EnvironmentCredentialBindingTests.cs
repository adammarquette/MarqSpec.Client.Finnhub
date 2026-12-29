using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests.Configuration;

/// <summary>
/// The API key must arrive from the environment even when the host's <see cref="IConfiguration"/> has no
/// environment-variable provider — <c>AddFinnhubClient</c> accepts any configuration, so the extension reads both
/// conventions itself, as ProjectX does for its credentials.
/// </summary>
[Collection(EnvironmentCollection.Name)]
public sealed class EnvironmentCredentialBindingTests : IDisposable
{
    private const string Flat = "FINNHUB_API_KEY";
    private const string SectionScoped = "Finnhub__ApiKey";

    public EnvironmentCredentialBindingTests() => Clear();

    public void Dispose() => Clear();

    private static void Clear()
    {
        Environment.SetEnvironmentVariable(Flat, null);
        Environment.SetEnvironmentVariable(SectionScoped, null);
    }

    private static FinnhubOptions Resolve(string? configuredKey = null)
    {
        Dictionary<string, string?> values = [];
        if (configuredKey is not null)
        {
            values["Finnhub:ApiKey"] = configuredKey;
        }

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        using ServiceProvider provider = new ServiceCollection()
            .AddFinnhubClient(configuration)
            .BuildServiceProvider();

        return provider.GetRequiredService<IOptions<FinnhubOptions>>().Value;
    }

    [Fact]
    public void ApiKey_ShouldComeFromTheFlatVariable_WhenItIsSet()
    {
        Environment.SetEnvironmentVariable(Flat, "from-flat");

        Resolve(configuredKey: "from-config").ApiKey.Should().Be("from-flat");
    }

    [Fact]
    public void ApiKey_ShouldComeFromTheSectionScopedVariable_WhenTheFlatOneIsUnset()
    {
        Environment.SetEnvironmentVariable(SectionScoped, "from-section-scoped");

        Resolve(configuredKey: "from-config").ApiKey.Should().Be("from-section-scoped");
    }

    [Fact]
    public void ApiKey_ShouldPreferTheFlatVariable_WhenBothAreSet()
    {
        Environment.SetEnvironmentVariable(Flat, "from-flat");
        Environment.SetEnvironmentVariable(SectionScoped, "from-section-scoped");

        Resolve().ApiKey.Should().Be("from-flat");
    }

    [Fact]
    public void ApiKey_ShouldComeFromConfiguration_WhenNoVariableIsSet()
    {
        Resolve(configuredKey: "from-config").ApiKey.Should().Be("from-config");
    }

    [Fact]
    public void Resolving_ShouldFailNamingTheVariable_WhenTheKeyIsSetNowhere()
    {
        Action act = () => Resolve();

        act.Should().Throw<OptionsValidationException>().WithMessage("*FINNHUB_API_KEY*");
    }
}
