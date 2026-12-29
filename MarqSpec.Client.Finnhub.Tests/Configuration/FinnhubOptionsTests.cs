using FluentAssertions;
using MarqSpec.Client.Finnhub.Configuration;
using Microsoft.Extensions.Configuration;

namespace MarqSpec.Client.Finnhub.Tests.Configuration;

/// <summary>
/// <see cref="FinnhubOptions.Validate"/> — the one place every client and the host's start-up check agree on what
/// a usable configuration is.
/// </summary>
public class FinnhubOptionsTests
{
    private static FinnhubOptions Valid() => new() { ApiKey = "token-not-a-secret" };

    [Fact]
    public void SectionName_ShouldBeFinnhub()
    {
        FinnhubOptions.SectionName.Should().Be("Finnhub");
        FinnhubOptions.ApiKeyEnvironmentVariable.Should().Be("FINNHUB_API_KEY");
    }

    [Fact]
    public void Validate_ShouldNotThrow_WhenTheKeyIsSetAndDefaultsAreKept()
    {
        Action act = () => Valid().Validate();

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_ShouldThrowNamingTheEnvironmentVariable_WhenTheApiKeyIsMissing(string apiKey)
    {
        FinnhubOptions options = Valid();
        options.ApiKey = apiKey;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*FINNHUB_API_KEY*");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/api/v1")]
    [InlineData("ftp://finnhub.io/api/v1")]
    [InlineData("wss://finnhub.io/api/v1")]
    public void Validate_ShouldThrow_WhenTheBaseUrlIsNotAnAbsoluteHttpUrl(string baseUrl)
    {
        FinnhubOptions options = Valid();
        options.BaseUrl = baseUrl;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*BaseUrl*");
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://ws.finnhub.io")]
    [InlineData("ws.finnhub.io")]
    public void Validate_ShouldThrow_WhenTheWebsocketUrlIsNotAnAbsoluteWsUrl(string websocketUrl)
    {
        FinnhubOptions options = Valid();
        options.WebsocketUrl = websocketUrl;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*WebsocketUrl*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ShouldThrow_WhenMaxSubscribedSymbolsIsBelowOne(int cap)
    {
        FinnhubOptions options = Valid();
        options.MaxSubscribedSymbols = cap;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxSubscribedSymbols*");
    }

    [Fact]
    public void Validate_ShouldNameEveryProblem_WhenSeveralValuesAreWrong()
    {
        // One start-up failure should be enough to fix the whole configuration, not one key per restart.
        FinnhubOptions options = new() { ApiKey = string.Empty, BaseUrl = "nope", MaxSubscribedSymbols = 0 };

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().ContainAll("FINNHUB_API_KEY", "BaseUrl", "MaxSubscribedSymbols");
    }

    [Fact]
    public void RetryOptions_ShouldDefaultToThreeRetriesFromOneSecondCappedAtTen()
    {
        RetryOptions retry = Valid().RetryOptions;

        retry.MaxRetries.Should().Be(3);
        retry.InitialDelay.Should().Be(TimeSpan.FromSeconds(1));
        retry.MaxDelay.Should().Be(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void Validate_ShouldThrow_WhenMaxRetriesIsOutOfRange(int maxRetries)
    {
        FinnhubOptions options = Valid();
        options.RetryOptions.MaxRetries = maxRetries;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxRetries*");
    }

    [Fact]
    public void Validate_ShouldThrow_WhenTheInitialDelayIsNotPositive()
    {
        FinnhubOptions options = Valid();
        options.RetryOptions.InitialDelay = TimeSpan.Zero;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*InitialDelay*");
    }

    [Fact]
    public void Validate_ShouldThrow_WhenTheMaxDelayIsBelowTheInitialDelay()
    {
        FinnhubOptions options = Valid();
        options.RetryOptions.InitialDelay = TimeSpan.FromSeconds(5);
        options.RetryOptions.MaxDelay = TimeSpan.FromSeconds(1);

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxDelay*");
    }

    [Fact]
    public void Validate_ShouldThrow_WhenRetryOptionsIsNull()
    {
        FinnhubOptions options = Valid();
        options.RetryOptions = null!;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*RetryOptions*");
    }

    // --- The trade stream's reconnect and close settings (gh#25) ---

    [Fact]
    public void WebSocket_ShouldDefaultToOneSecondDoublingToThirtyWithAFiveSecondClose()
    {
        WebSocketOptions defaults = new FinnhubOptions().WebSocketOptions;

        defaults.InitialReconnectDelay.Should().Be(TimeSpan.FromSeconds(1));
        defaults.MaxReconnectDelay.Should().Be(TimeSpan.FromSeconds(30));
        defaults.CloseTimeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void WebSocket_ShouldBindFromTheFinnhubSection()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Finnhub:WebSocketOptions:InitialReconnectDelay"] = "00:00:02",
                ["Finnhub:WebSocketOptions:MaxReconnectDelay"] = "00:01:00",
                ["Finnhub:WebSocketOptions:CloseTimeout"] = "00:00:03",
            })
            .Build();
        FinnhubOptions options = new();

        configuration.GetSection(FinnhubOptions.SectionName).Bind(options);

        options.WebSocketOptions.InitialReconnectDelay.Should().Be(TimeSpan.FromSeconds(2));
        options.WebSocketOptions.MaxReconnectDelay.Should().Be(TimeSpan.FromMinutes(1));
        options.WebSocketOptions.CloseTimeout.Should().Be(TimeSpan.FromSeconds(3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ShouldThrow_WhenTheInitialReconnectDelayIsNotPositive(int milliseconds)
    {
        // A zero delay is the tight reconnect loop this setting exists to prevent.
        FinnhubOptions options = Valid();
        options.WebSocketOptions.InitialReconnectDelay = TimeSpan.FromMilliseconds(milliseconds);

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*InitialReconnectDelay*");
    }

    [Fact]
    public void Validate_ShouldThrow_WhenTheMaxReconnectDelayIsBelowTheInitialDelay()
    {
        FinnhubOptions options = Valid();
        options.WebSocketOptions.InitialReconnectDelay = TimeSpan.FromSeconds(10);
        options.WebSocketOptions.MaxReconnectDelay = TimeSpan.FromSeconds(5);

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*MaxReconnectDelay*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_ShouldThrow_WhenTheCloseTimeoutIsNotPositive(int milliseconds)
    {
        FinnhubOptions options = Valid();
        options.WebSocketOptions.CloseTimeout = TimeSpan.FromMilliseconds(milliseconds);

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*CloseTimeout*");
    }

    [Fact]
    public void Validate_ShouldThrow_WhenTheWebSocketSectionIsNull()
    {
        FinnhubOptions options = Valid();
        options.WebSocketOptions = null!;

        Action act = () => options.Validate();

        act.Should().Throw<InvalidOperationException>().WithMessage("*WebSocketOptions*");
    }
}
