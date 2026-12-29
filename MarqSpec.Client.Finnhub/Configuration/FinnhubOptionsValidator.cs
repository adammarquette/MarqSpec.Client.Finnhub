using Microsoft.Extensions.Options;

namespace MarqSpec.Client.Finnhub.Configuration;

/// <summary>
/// Runs <see cref="FinnhubOptions"/> validation through the options pipeline, so a host registered with
/// <c>AddFinnhubClient</c> fails at start rather than on the first call.
/// </summary>
internal sealed class FinnhubOptionsValidator : IValidateOptions<FinnhubOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, FinnhubOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        IReadOnlyList<string> errors = options.GetValidationErrors();
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
