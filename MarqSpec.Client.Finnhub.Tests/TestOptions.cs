using MarqSpec.Client.Finnhub.Configuration;
using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Tests;

/// <summary>Wraps a <see cref="FinnhubOptions"/> the way the options pipeline hands it to a constructor.</summary>
internal static class TestOptions
{
    public static IOptions<FinnhubOptions> Create(FinnhubOptions options) =>
        Microsoft.Extensions.Options.Options.Create(options);
}
