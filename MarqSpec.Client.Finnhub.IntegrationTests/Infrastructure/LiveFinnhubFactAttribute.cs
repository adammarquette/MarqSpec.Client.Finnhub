using MarqSpec.Client.Finnhub.Configuration;
using Microsoft.Extensions.Configuration;

namespace MarqSpec.Client.Finnhub.IntegrationTests.Infrastructure;

/// <summary>
/// A fact that runs only when a real Finnhub API key is present, and says how to supply one when it is not.
/// </summary>
/// <remarks>
/// The skip reads the same sources the client resolves its key from (R-8), so it can genuinely become false: set
/// the key and the test runs. A hardcoded <c>Skip</c> would be a deletion with better manners.
/// <para>
/// Pair it with <c>[Trait("Category", "Live")]</c>. CI filters the tier out with <c>Category!=Live</c> and has no
/// key, so a live test is a confirmation run on a developer's machine, never a required check.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LiveFinnhubFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute, skipping when no key is present.</summary>
    public LiveFinnhubFactAttribute()
    {
        if (LiveFinnhubCredentials.Available)
        {
            return;
        }

        Skip = $"No Finnhub API key. Set {FinnhubOptions.ApiKeyEnvironmentVariable} (or {FinnhubOptions.SectionName}__ApiKey, "
            + "or `dotnet user-secrets set Finnhub:ApiKey ...` in this project) to run the live tier. "
            + "The fake-server tier covers these paths without one.";
    }
}

/// <summary>Resolves the live-tier key from the environment or user secrets. Never logged.</summary>
public static class LiveFinnhubCredentials
{
    // Read once, before any test runs. A fake-tier test that sets FINNHUB_API_KEY to prove the fake ignores it
    // cannot then change whether, or with what, the live tier runs.
    private static readonly Lazy<string?> _apiKey = new(() =>
    {
        IConfiguration secrets = new ConfigurationBuilder()
            .AddUserSecrets(typeof(LiveFinnhubCredentials).Assembly, optional: true)
            .Build();

        return FirstNonEmpty(
            Environment.GetEnvironmentVariable(FinnhubOptions.ApiKeyEnvironmentVariable),
            Environment.GetEnvironmentVariable($"{FinnhubOptions.SectionName}__ApiKey"),
            secrets[$"{FinnhubOptions.SectionName}:ApiKey"]);
    });

    /// <summary>Whether a key is present.</summary>
    public static bool Available => !string.IsNullOrWhiteSpace(_apiKey.Value);

    /// <summary>The key, or null. Hand it to configuration only; never to a log, an assertion message or output.</summary>
    internal static string? ApiKey => _apiKey.Value;

    private static string? FirstNonEmpty(params string?[] values) =>
        Array.Find(values, value => !string.IsNullOrWhiteSpace(value));
}
