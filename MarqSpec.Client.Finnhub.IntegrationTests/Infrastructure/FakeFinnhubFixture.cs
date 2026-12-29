using System.Net.Http.Json;
using MarqSpec.Client.Finnhub.Configuration;
using MarqSpec.Client.Finnhub.DependencyInjection;
using MarqSpec.Client.Finnhub.FakeServer;
using MarqSpec.Client.Finnhub.FakeServer.State;
using MarqSpec.Client.Finnhub.FakeServer.Streaming;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;

/// <summary>
/// Starts the fake Finnhub server on an ephemeral Kestrel port and hands out clients pointed at it.
/// </summary>
/// <remarks>
/// Started in-process, so the tier runs from a bare <c>dotnet test</c> with no container and no credential. Set
/// <c>FINNHUB_FAKE_SERVER_URL</c> to run against a separately started instance instead
/// (<c>dotnet run --project MarqSpec.Client.Finnhub.FakeServer</c>), which is the same application.
/// </remarks>
public sealed class FakeFinnhubFixture : IAsyncLifetime
{
    /// <summary>The placeholder token every fake-tier client sends. Not a secret; the fake accepts only this.</summary>
    public const string Token = FakeFinnhubState.AcceptedToken;

    private WebApplication? _app;

    /// <summary>Base address of the running server, e.g. <c>http://127.0.0.1:51234</c>.</summary>
    public string BaseAddress { get; private set; } = string.Empty;

    /// <summary>The REST base the clients are pointed at.</summary>
    public string RestBaseUrl => $"{BaseAddress}/api/v1";

    /// <summary>The websocket endpoint the trade stream is pointed at.</summary>
    public string WebsocketUrl => "ws" + BaseAddress["http".Length..];

    /// <summary>A bare HTTP client for driving the <c>/_control</c> surface.</summary>
    public HttpClient Control { get; private set; } = new();

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        string? external = Environment.GetEnvironmentVariable("FINNHUB_FAKE_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(external))
        {
            BaseAddress = external.TrimEnd('/');
        }
        else
        {
            _app = FakeFinnhubHost.Build([], "http://127.0.0.1:0");
            await _app.StartAsync();

            IServerAddressesFeature addresses =
                _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
                ?? throw new InvalidOperationException("Kestrel reported no server addresses.");
            BaseAddress = addresses.Addresses.First().TrimEnd('/');
        }

        Control = new HttpClient { BaseAddress = new Uri(BaseAddress) };
        await ResetAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        Control.Dispose();

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    /// <summary>Clears recorded requests and faults, and drops every open socket.</summary>
    public async Task ResetAsync()
    {
        using HttpResponseMessage response = await Control.PostAsync("/_control/reset", content: null);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Arms a fault on one REST path until the next reset.</summary>
    public async Task ArmFaultAsync(FaultDirective fault)
    {
        using HttpResponseMessage response = await Control.PostAsJsonAsync("/_control/fault", fault);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The REST requests that reached <paramref name="path"/>, as the server recorded them.</summary>
    public async Task<IReadOnlyList<RecordedRequest>> RequestsToAsync(string path)
    {
        RequestLog? log = await Control.GetFromJsonAsync<RequestLog>($"/_control/requests?path={Uri.EscapeDataString(path)}");
        return log?.Requests ?? [];
    }

    /// <summary>What the websocket has seen: handshakes, open sockets and their subscriptions, received frames.</summary>
    public async Task<SocketSnapshot> SocketAsync() =>
        await Control.GetFromJsonAsync<SocketSnapshot>("/_control/socket")
        ?? throw new InvalidOperationException("The fake returned no socket state.");

    /// <summary>Pushes trades to the sockets subscribed to their symbols.</summary>
    /// <returns>How many sockets received a frame.</returns>
    public async Task<int> EmitTradesAsync(params TradeSeed[] trades)
    {
        using HttpResponseMessage response = await Control.PostAsJsonAsync("/_control/socket/trades", new { trades });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Delivered>())?.delivered ?? 0;
    }

    /// <summary>Pushes a frame verbatim to every open socket.</summary>
    public async Task EmitRawAsync(string frame)
    {
        using HttpResponseMessage response = await Control.PostAsJsonAsync("/_control/socket/raw", new { frame });
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Aborts every open socket without a close frame.</summary>
    /// <returns>How many were dropped.</returns>
    public async Task<int> DropSocketsAsync()
    {
        using HttpResponseMessage response = await Control.PostAsync("/_control/socket/drop", content: null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Dropped>())?.dropped ?? 0;
    }

    /// <summary>
    /// Polls the socket state until <paramref name="condition"/> holds, or fails the test naming what it waited for.
    /// </summary>
    public async Task<SocketSnapshot> WaitForSocketAsync(
        Func<SocketSnapshot, bool> condition, string waitingFor, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        SocketSnapshot snapshot = await SocketAsync();
        while (!condition(snapshot))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"Timed out waiting for {waitingFor}. Last socket state: {System.Text.Json.JsonSerializer.Serialize(snapshot)}");
            }

            await Task.Delay(25);
            snapshot = await SocketAsync();
        }

        return snapshot;
    }

    /// <summary>
    /// A service provider with the clients registered by <c>AddFinnhubClient</c> against the fake.
    /// </summary>
    /// <remarks>
    /// <b>This tier must be incapable of reaching the real Finnhub.</b> <c>AddFinnhubClient</c> lets a
    /// <c>FINNHUB_API_KEY</c> in the environment win over configuration, so the token and both endpoints are pinned
    /// again with <c>PostConfigure</c>, which runs after it. A developer's real key in their shell is never sent,
    /// not even to the fake, and the process environment is left alone for the live tier.
    /// </remarks>
    /// <param name="configure">Edits the <c>Finnhub:*</c> settings before they are bound.</param>
    public ServiceProvider BuildClient(Action<Dictionary<string, string?>>? configure = null)
    {
        Dictionary<string, string?> settings = new()
        {
            ["Finnhub:ApiKey"] = Token,
            ["Finnhub:BaseUrl"] = RestBaseUrl,
            ["Finnhub:WebsocketUrl"] = WebsocketUrl,

            // Short reconnect delays, so a forced drop or a refused handshake recovers in milliseconds, not the
            // 1-second default.
            ["Finnhub:WebSocketOptions:InitialReconnectDelay"] = "00:00:00.050",
            ["Finnhub:WebSocketOptions:MaxReconnectDelay"] = "00:00:00.500",

            // One quick retry, so a fault test exercises the resilience handler without waiting out its default
            // back-off. A Retry-After above MaxDelay is not retried: it surfaces at once with the wait it asked for.
            ["Finnhub:RetryOptions:MaxRetries"] = "1",
            ["Finnhub:RetryOptions:InitialDelay"] = "00:00:00.010",
            ["Finnhub:RetryOptions:MaxDelay"] = "00:00:00.100",
        };

        configure?.Invoke(settings);

        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        ServiceCollection services = new();
        services.AddLogging();
        services.AddFinnhubClient(configuration);
        services.PostConfigure<FinnhubOptions>(options =>
        {
            options.ApiKey = settings["Finnhub:ApiKey"] ?? string.Empty;
            options.BaseUrl = settings["Finnhub:BaseUrl"] ?? RestBaseUrl;
            options.WebsocketUrl = settings["Finnhub:WebsocketUrl"] ?? WebsocketUrl;
        });

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private sealed record RequestLog(string Path, IReadOnlyList<RecordedRequest> Requests);

#pragma warning disable IDE1006, SA1300 // Wire names from the control surface.
    private sealed record Delivered(int delivered);

    private sealed record Dropped(int dropped);
#pragma warning restore IDE1006, SA1300
}

/// <summary>Shares one fake server across the fake-tier test classes, which run one at a time.</summary>
[CollectionDefinition(Name)]
public sealed class FakeFinnhubCollection : ICollectionFixture<FakeFinnhubFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "fake-finnhub";
}
