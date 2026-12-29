using MarqSpec.Client.Finnhub.FakeServer;

// Standalone entry point: `dotnet run --project MarqSpec.Client.Finnhub.FakeServer --urls http://127.0.0.1:5080`.
// The integration tests do not use this; they host FakeFinnhubHost in-process on an ephemeral port.
var app = FakeFinnhubHost.Build(args);
await app.RunAsync();
