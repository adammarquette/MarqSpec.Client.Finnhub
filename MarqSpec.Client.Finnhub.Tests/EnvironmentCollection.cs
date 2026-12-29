namespace MarqSpec.Client.Finnhub.Tests;

/// <summary>
/// Serializes the test classes that read or write process-wide environment variables. xUnit runs classes in
/// parallel, so a class that sets <c>FINNHUB_API_KEY</c> would otherwise change what another class resolves.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EnvironmentCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "Finnhub environment";
}
