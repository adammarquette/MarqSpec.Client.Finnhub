using System.Text.Json;
using System.Text.Json.Serialization;
using MarqSpec.Client.Finnhub.Api.Models;

namespace MarqSpec.Client.Finnhub.Api.Rest;

/// <summary>
/// Source-generated JSON metadata for every REST response type. Refit reads bodies through this context rather
/// than by reflection, which keeps the library trim- and Native-AOT-safe (ADR-0004). A new endpoint's response
/// type must be added here, or reading it fails at runtime.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(List<FinnhubNewsArticle>))]
[JsonSerializable(typeof(FinnhubQuotePayload))]
internal sealed partial class FinnhubJsonContext : JsonSerializerContext;
