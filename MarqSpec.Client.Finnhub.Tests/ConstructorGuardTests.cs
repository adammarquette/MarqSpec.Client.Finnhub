using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.WebSocket;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests;

/// <summary>
/// Every public constructor refuses a missing dependency by name, before it touches the configuration. A consumer
/// wiring the types by hand learns which argument it forgot, not a <see cref="NullReferenceException"/> on first use.
/// </summary>
public class ConstructorGuardTests
{
    private static readonly IOptions<FinnhubOptions> _validOptions =
        TestOptions.Create(new FinnhubOptions { ApiKey = "token-not-a-secret" });

    public static TheoryData<string, Action> MissingArguments() => new()
    {
        { "httpClient", () => _ = new FinnhubNewsClient(null!, _validOptions, NullLogger<FinnhubNewsClient>.Instance) },
        { "options", () => _ = new FinnhubNewsClient(new HttpClient(), null!, NullLogger<FinnhubNewsClient>.Instance) },
        { "logger", () => _ = new FinnhubNewsClient(new HttpClient(), _validOptions, null!) },
        {
            "httpClient",
            () => _ = new FinnhubMarketDataClient(null!, _validOptions, NullLogger<FinnhubMarketDataClient>.Instance)
        },
        {
            "options",
            () => _ = new FinnhubMarketDataClient(new HttpClient(), null!, NullLogger<FinnhubMarketDataClient>.Instance)
        },
        { "logger", () => _ = new FinnhubMarketDataClient(new HttpClient(), _validOptions, null!) },
        {
            "socketFactory",
            () => _ = new FinnhubQuoteStream(null!, _validOptions, NullLogger<FinnhubQuoteStream>.Instance)
        },
        {
            "options",
            () => _ = new FinnhubQuoteStream(() => null!, null!, NullLogger<FinnhubQuoteStream>.Instance)
        },
        { "logger", () => _ = new FinnhubQuoteStream(() => null!, _validOptions, null!) },
    };

    [Theory]
    [MemberData(nameof(MissingArguments))]
    public void Constructor_ShouldNameTheMissingArgument(string parameter, Action construct)
    {
        construct.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be(parameter);
    }
}
