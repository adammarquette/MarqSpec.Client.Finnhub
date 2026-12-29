# ADR-0004 — REST endpoints are declared with Refit

**Status:** Accepted (2026-12-08, gh#27)

## Context

Until gh#27 each REST client built its own request: it concatenated `BaseUrl` and a path, escaped the query by
hand, added the `X-Finnhub-Token` header, called `SendAsync`, and deserialized the body. Two endpoints meant two
copies of that code, and the copies had already drifted: the quote client mapped HTTP 429 to
`FinnhubRateLimitException` while the news client let it escape as `HttpRequestException` (defect 1 in the
scaffold review).

The sibling client, MarqSpec.Client.ProjectX, declares its REST surface as a Refit interface over the typed
`HttpClient`. Adam chose to follow it (decision D7 of the review: "Refit + resilience"), and company news (R-2)
and later endpoints would otherwise each add a third hand-built request.

## Decision

**The REST endpoints are one internal Refit interface, `Api/Rest/IFinnhubRestApi`.**

- The proxy is built over the injected typed `HttpClient` with `RestService.ForGenerated` (Refit's source
  generator; no runtime reflection). The public client constructors are unchanged.
- `FinnhubOptions.BaseUrl` becomes the client's base address when the host has not set one.
- The token is a `[Header("X-Finnhub-Token")]` parameter on every method, so it can never land in a REST URL
  (R-8).
- Each method returns `IApiResponse<T>`, not `T`: a non-success status comes back as data the client reads
  (status, `Retry-After`) and maps to the library's own error model (ADR-0005). Refit's `ApiException` never
  reaches a consumer.
- Bodies are read through a source-generated `JsonSerializerContext` (`FinnhubJsonContext`, web defaults). Every
  response type must be listed there; Refit 18 does not fall back to reflection.
- The interface and the wire payloads are **internal**. The public surface stays `IFinnhubNewsClient` and
  `IFinnhubMarketDataClient`, which return the library's models.

Package: `Refit` 18.0.0 (ProjectX pins 16.4.0; 18 is current and keeps the same model).

## Alternatives considered

**Keep hand-built `HttpRequestMessage`s and extract a shared helper.** Genuinely tempting: no new dependency,
and a helper would have fixed the 429 drift. Rejected because it rebuilds, per endpoint, what Refit already does
(path and query encoding, headers, deserialization), and because ProjectX is the reference this repository is
asked to follow. One way of writing a REST call across the family is worth one dependency.

**Make the Refit interface public.** Rejected: consumers would bind to Refit's `IApiResponse` and to Finnhub's
single-letter wire fields. Keeping it internal leaves the public types as the contract.

**Return `Task<T>` and catch Refit's `ApiException`.** Rejected: it turns every non-success into an exception only
to turn it into another one, and loses nothing the `IApiResponse` form does not already give.

**Refit's reflection serializer (`Refit.Reflection`).** Rejected: an extra package and not trim-safe, when two
response types fit a source-generated context.

## Consequences

- New dependency surface: `Refit` and its `ReactiveUI.Primitives` dependency flow to every consumer.
- Adding an endpoint is a method on the interface plus its response type in `FinnhubJsonContext`.
- A test double for the transport must behave like a real primary handler: Refit reads
  `HttpResponseMessage.RequestMessage` when a call fails, so a fake handler must set it.
- Breaking for consumers that caught `HttpRequestException` from news; see ADR-0005.

## Follow-ups

- Company news (R-2) lands as a second method on `IFinnhubRestApi`.
