# Engineering Standards — MarqSpec.Client.Finnhub

The stack, standards and testing source of truth for **MarqSpec.Client.Finnhub**.

<!-- guide: one paragraph naming the product's primary interface (an HTTP API, a UI, a CLI, a protocol server)
     and the project that hosts it (`MarqSpec.Client.Finnhub.Api`), and saying that this surface is the solution's public
     contract. Then route the reader: §4 covers the interface, §12 the hosting and authentication model, §13
     interface documentation, and §16 any text a model reads as prompt; §3 and §5 govern the services behind it. -->

---

## Deviations from the scaffold

This repository was retrofitted with marqspec-scaffold (`--profile minimal`, gh#17).
Its standards apply here except where a decision below overrides them. Each was the maintainer's call on
2026-12-08, and the sections that state the scaffold's default point back here. Where this document and an
existing ADR differ, the ADR wins.

| # | The scaffold says | This repository does | Why |
|---|---|---|---|
| D1 | Branches `develop → staging → master` | `develop → staging → main` | `main` is the production branch already used by the ProjectX sibling. Read `master` as `main` wherever a contract names it |
| D2 | Code under `src/`, tests under `src/tests/`, unit tier `<Ns>.UnitTests` | Root-level `MarqSpec.Client.Finnhub/`, `MarqSpec.Client.Finnhub.Tests/`, `MarqSpec.Client.Finnhub.IntegrationTests/`, solution `MarqSpec.Client.Finnhub.slnx` at the root | The layout of the ProjectX sibling this client follows. Read `src/MarqSpec.Client.Finnhub.slnx` as the root solution, `src/<project>` as the root project folder, and `MarqSpec.Client.Finnhub.UnitTests` as `MarqSpec.Client.Finnhub.Tests` wherever a document or contract names them. The scaffold's `src/AGENTS.md` pointers are replaced by the project folders' own `AGENTS.md` files |
| D3 | One `<Version>` in `Directory.Build.props`, enforced by `scripts/check-versions.sh` | MinVer: the `v*` git tag on `main` is the version, and no file declares one ([ADR-0001](adr/0001-tag-driven-versioning.md)) | Tag-driven versioning was already decided. `check-versions.sh` is not installed, and `pr.yml` does not run it |
| D4 | Discord chat, the external-knowledge wiki and a GitHub Projects board | None of the three for now | Minimal profile. Work is tracked as GitHub issues with `work:*` and `Work Estimate` labels ([`CONTRIBUTING.md`](../CONTRIBUTING.md)), with no board and no pinned lead issue. A contract's link to the lead issue does not apply until one is pinned |
| D6 | `docs.yml` runs lychee over the Markdown as the `Link check` job | `docs.yml` runs only `scripts/check-docs.py`, as the `Docs check` job; links are checked by `ci.yml`'s `docs` job (`scripts/check-doc-links.sh`) | One link checker instead of two. That script resolves a link's file but not its `#anchor`, so a broken in-page anchor passes CI. A `sync.py` re-run that brings lychee back is to be reverted |
| D7 | A PR into `develop` comes from a `<type>/<id>_<slug>` branch that `scripts/claim.sh` makes, or fails the `PR hygiene` job | A `claude/` head branch is exempt from that branch-name rule, as `dependabot/` and `renovate/` are; its body is still checked for the issue link and the `Assisted-by:` line | The maintainer waived the rule for every PR here, 2026-12-08 (gh#32). Agent sessions push `claude/` branches, so every one of their PRs failed on the name alone. Read the branch-name rule as not applying to a `claude/` branch wherever a contract states it |

**This document is not backfilled yet.** Sections still holding `<!-- guide: … -->` comments describe the
scaffold's default for a hosted product (an API host, persistence, a deployed environment). This repository is a
data-only client library, so those sections apply only where they make sense for a library until they are
filled in. [`architecture.md`](architecture.md) and the PRD describe what exists today.

---

## 1. Runtime & Language

### .NET

- **.NET 10 (LTS)** — long-term support (~3-year window), the right call for a long-lived service (avoids a
  forced runtime migration mid-life).
- **C#** latest language version enabled (`<LangVersion>latest</LangVersion>`).
- **Nullable reference types ON** solution-wide (`<Nullable>enable</Nullable>`).
- **Warnings as errors** (`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`), plus
  `<AnalysisLevel>latest-recommended</AnalysisLevel>`.
- **Implicit usings** on; **file-scoped namespaces** required, as a build error: the root `.editorconfig` sets
  the severity, and `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>` makes every build apply it.
- **These are declared once, in the root `Directory.Build.props`**, and not repeated per project. The SDK is
  pinned by `global.json` (`sdk.version`, with an explicit `rollForward` policy), placed where every `dotnet`
  command the repo documents is run from.

---

## 2. Dependency Manifest

Every dependency has a stated purpose and a known license, and every version is pinned once — by a central
manifest or a committed lock — for the whole repository. Minimums below are floors; **note the caps** where a
newer major version changes licensing or compatibility. Each language's subsection names its manifest, its
vulnerability audit and its license check.

> **This manifest is scaffolding.** The packages below are the best choices known when this repository was
> generated (2026-12-08), not a ruling that outlives better options. **The maintainer may swap any of them out.**
> When that happens the swap is one PR: the row is replaced with the new package, its minimum version, purpose
> and license, plus a link to the issue where the maintainer asked for it; every rule here that named the old
> package follows the new one; and the wrapper around it (§3) absorbs the change, with its tests proving the
> behaviour the code relies on still holds. A maintainer's choice overrides this table — the table is then
> updated to say so, never argued back.

### .NET — Central Package Management

**Target: Central Package Management** (`Directory.Packages.props`). If it is not in place yet, adding it is its
own change, which moves every version into it at once (enabling it with versions still in the project files
fails restore with NU1008). Once in place, versions are declared once for the whole solution. Minimums below are
floors; **note the caps** where a newer major version changes licensing or compatibility. **Framework packages
track the runtime:** a `Microsoft.Extensions.*` or EF Core package is on the .NET 10 line, never an older major
that happens to restore.

| Package | Minimum version | Purpose | Notes |
|---|---|---|---|
| <!-- guide: the interface framework package(s) --> | | The primary interface (§4) | A major bump is taken deliberately (§14) |
| **Microsoft.Extensions.Hosting** | `10.0.12` | Generic host: DI, configuration, logging, lifetime | Must be on the .NET 10 line |
| **Microsoft.EntityFrameworkCore** (+ `.Design`, provider package) | `10.0.0` | Persistence, in the library that owns it | .NET 10 EF Core major |
| **Refit** (+ `.HttpClientFactory`) | `13.1.0` | Typed clients for any external REST API the services call | Only when an external API exists (§5) |
| **Microsoft.Extensions.Http.Resilience** | `10.0.0` | Retry w/ backoff, timeout, circuit breaker on outbound calls | Polly-v8-based standard for `HttpClient` pipelines (§5) |
| **OpenTelemetry** (+ `.Extensions.Hosting`, `.Exporter.OpenTelemetryProtocol`) | `1.16.0` | Traces, metrics, OTLP export | Provider-agnostic (§7) |
| **xunit** · **xunit.runner.visualstudio** | as `dotnet new` pins them | The xUnit test framework and its runner | Test projects only; see §8 |
| **Microsoft.NET.Test.Sdk** | `18.7.0` | Test host for `dotnet test` | Test projects only |
| **FakeItEasy** | `9.0.1` | Test doubles in the unit tier only | MIT |
| **FluentAssertions** | `7.2.2` (**`< 8.0.0`**) | Assertions in the unit and integration tiers | ⚠️ **License:** v8.0+ is commercial; v7.x is Apache-2.0. Pinned **`< 8.0.0`** |
| **coverlet.collector** | `6.0.4` | Line coverage for the unit tier | Informational (§8.1) |


License check: `dotnet-project-licenses`, to be checked in CI; until then, by the reviewer.

**The companion rule, for vulnerabilities.** NuGet's own audit gates every build: the root
`Directory.Build.props` declares `NuGetAudit` / `NuGetAuditMode=all` / `NuGetAuditLevel=low`, and
`TreatWarningsAsErrors` turns `NU1901`–`NU1904` into errors, so a package under advisory fails `dotnet restore`
rather than merging. Vulnerable packages frequently arrive *transitively*, which is why the mode is `all`. The
fix is a security pin in `Directory.Packages.props` naming the advisory it resolves. **Treat an `NU190x` as
"bump the pin", never as "suppress the audit"**. The last guard below runs in `pr.yml`; the others are
to be checked in CI; until then, by the reviewer:

- An `NU190x` in any `NoWarn`, `WarningsNotAsErrors` or the root `.editorconfig`'s severities is refused, and so
  is a `<NuGetAuditSuppress>` item.
- The four properties (the three audit properties plus `TreatWarningsAsErrors`) must be live, correctly spelled
  and declared exactly once in the root `Directory.Build.props`. Redeclaring them anywhere else is refused,
  including in a nested `Directory.Build.props`, which MSBuild takes *instead of* the root one.
- **A regex check over XML cannot be complete**, so it is paired with a check of the **evaluated** values
  (`dotnet msbuild -getProperty:`/`-getItem:` under both `Debug` and `Release`), covering the four properties,
  `NuGetAuditSuppress`, `NoWarn`, `WarningsNotAsErrors` and `NoWarn` metadata on a `PackageReference`.
- A third guard lists vulnerable packages directly (`dotnet list package --vulnerable --include-transitive`),
  honouring none of the above. A non-empty list beside a green restore is a disagreement and reddens the job.

**Known blind spots:** a nested `.editorconfig`, a build-time override passed as a global property or environment
variable, a `Condition` keyed on anything but `Configuration`, and a property set by a target at build time.

**Rule:** every third-party package must have a stated purpose and a known license, so a transitive bump into
a restrictive license is caught, not discovered: to be checked in CI; until then, by the reviewer. **An advisory
means "bump the pin", never "suppress the audit".**

---

## 3. Coding Standards

The rules every language here follows, then each language's idioms.

- **The interface is thin.** An interface entry point validates and maps its arguments, calls one service, and
  maps the result (§4). Business rules and persistence live in library projects, which never reference the
  interface framework.
- **Domain primitives** for values that stringly-typing would confuse — e.g. `OrderId`, `CustomerId`. Parse raw
  arguments into typed objects at the boundary (parse, don't validate).
- **Error handling:** catch the narrowest exception you can act on; never catch-and-swallow; let exceptions
  propagate when the caller can't recover. At the interface boundary, failures become the categorized results
  of §4.3. A caller never sees a raw exception, a stack trace, a secret or sensitive data.
- **No secrets in source or config files.** Credentials come from environment/secret store (§6).
- **No sensitive data (PII) in diagnostic logs, in errors returned to callers, or in telemetry** (§7).
- **Concurrency-safe.** A caller may issue concurrent requests, so interface classes and shared services are
  stateless where possible and have **no shared mutable state without synchronization**.
- **Designed for extensibility.** A new capability is **additive**: a new service method plus a new interface
  entry point, not a rewrite. Program to interfaces.
- **Fluent interfaces are the preferred coding pattern, for everything.** Where a library we use has a
  fluent, method-chaining API — queries, model and service configuration, HTTP pipelines, validation,
  assertions — use it rather than its attributes, annotations or an embedded query language. **This is a
  preference for how code is written, never for which package to use:** a package is chosen on its merits
  (§2 — fit, maintenance, license, security record), and a better package without a fluent API wins over a
  worse one with it. And design our own code that way: a builder or configuration type returns the object it
  configures (or a new immutable one) from each step, so a caller writes one chain that reads top to bottom in
  the order it runs.
  A chain composes, keeps each step named, and is checked by the compiler or type checker. Choose another
  shape only where a chain would hide a side effect or an `await`, and say why in a comment.
- **Wrap each preferred package behind our own extensions, where it can be.** The calls the code makes into a
  third-party package go through a small extension class of ours — extension methods where the language has
  them, a wrapper module of plain functions where it does not (each language's form is below) — named for what the code
  needs, not for the package's API. The rest of the code calls the wrapper. That keeps call sites readable,
  puts the package's API in one place, and gives a package upgrade one file to change. **The wrapper has its
  own unit tests**, which pin the package behaviour the code relies on — a default, a format, an exception
  type, an ordering — so a version bump that changes it fails the unit tier (§8.1) instead of production. A
  package used in exactly one place, or whose API is already what the code needs, does not need a wrapper.

### C# / .NET

Modern .NET idioms throughout.

- **Immutability by default.** `record` / `readonly record struct` for DTOs and value objects; `required`
  members over constructors-with-nulls; `init`-only setters. Mutable state is the exception.
- **`sealed` by default** on classes not designed for inheritance.
- **Dependency injection through the constructor** in services and data code. No static service locators, no
  `new` on service-layer types inside business logic, no ambient/global state. Everything is registered in the
  host's composition root (its `Program.cs`), through a registration extension per library project
  (`Add<Project>()`) so tests compose the same graph.
- **`System.Text.Json`** with source-generated contexts for results and DTOs; strict schemas are the contract.
- **Async all the way.** `async`/`await` end to end; **every** I/O method takes a `CancellationToken` and honors
  it. Every interface entry point takes one too, because the caller can cancel a call (§4.4). No
  `.Result`/`.Wait()`.
- **Exhaustive `switch` expressions** on enums; avoid a `default` that silently swallows new cases.
- **Extension classes for readability.** A reusable step, a query filter or a piece of composition goes
  behind a well-named extension method in a `static class <Concept>Extensions`, so the caller reads as a
  sentence: `services.AddOrders()`, `app.MapOrderEndpoints()`, `orders.ActiveFor(customerId)`,
  `modelBuilder.ConfigureOrders()`. One extension class per concept; an extension stays pure — no hidden I/O,
  no state — and is unit-tested like any other method. **This is also how a package is wrapped** (§3):
  `public static class PollyExtensions` / `RefitExtensions` / `JsonExtensions`, with their tests in
  `MarqSpec.Client.Finnhub.UnitTests` beside the classes they cover.
- **Entity Framework Core uses its fluent forms.** Queries are LINQ **method syntax** —
  `db.Orders.AsNoTracking().Where(o => o.CustomerId == id).OrderBy(o => o.PlacedAt).Select(...)` — never
  inline query syntax (`from o in db.Orders where … select o`). The model is configured with the **Fluent
  API** in `OnModelCreating` (`modelBuilder.Entity<Order>(order => { order.HasIndex(o => o.Number).IsUnique();
  order.Property(o => o.Number).HasMaxLength(32); })`), not with data annotations on the entities, so the
  entities stay plain and the mapping lives in one place.
- **A `DbContext` is never shared across calls.**

---

## 4. Interface Standards (the primary interface)

<!-- guide: the rules for the product's public interface, specialized to its framework (HTTP endpoints, UI,
     protocol tools, CLI commands). Keep the subsection numbers: other documents cite §4.2, §4.3 and §4.4. The
     transport-independent rules below are the floor; add the framework's own (its attributes, its error types,
     its metadata) in each subsection, with a short code example of a conforming entry point. -->

### 4.1 Transport and host

<!-- guide: the transport, the host that serves it, what may write to which output stream, how readiness is
     signalled (a health endpoint, or a clean start), and every artifact the product ships (an image, a package,
     a registry descriptor) with what must stay equal between them. -->

- **Startup fails fast and loudly.** Configuration is validated at startup (§6). On invalid configuration the
  process writes the reason to its diagnostic output and exits non-zero **before** it serves its first request.
- **Shipping as an image.** The primary artifact is the container image built from the root `Dockerfile`
  (non-root, `ENTRYPOINT` the application), once there is one: the scaffold ran without `--docker`, so
  there is no `Dockerfile` yet.
  The release pipeline here publishes a NuGet package, not an image
  ([`release.yml`](../.github/workflows/release.yml), ADR-0008): re-running the scaffold with `--profile core`
  would add the workflows that build an image on the release PR into `staging` and deploy that same image to
  production, never rebuilt (§14); `sync.py --profile core` then brings this section up to date.

### 4.2 Interface design

<!-- guide: add the framework's rules — how names are derived, what metadata every entry point declares
     (descriptions, side-effect hints, titles) and the code example. Declared side effects must tell the truth:
     one that understates them is a security defect (§11), not a style issue. -->

- **One entry point, one user-meaningful operation.** Name it for what it does to the domain, not for the code
  behind it. Prefer a few well-described entry points over many thin ones.
- **Names are contract.** Once an entry point ships, its name, its parameters' names and its result shape are
  public. Changing any of them is a breaking change (§14).
- **Every entry point and every parameter is described** — what it does, when to use it, its limits, and what
  each parameter means, including units, formats and defaults. Where a model reads the description, it is
  prompt text (§13, §16).
- **Arguments are untrusted input.** Validate every argument at the boundary: ranges, lengths, formats, and that
  referenced records exist and the caller may touch them. Parse arguments into domain primitives (§3). Never
  splice an argument into a query, a path or a command.
- **Only caller-supplied arguments go in the schema.** Services and `CancellationToken` are bound by the host.
  Anything that must be *trusted* (the current user, a tenant) comes from the host or DI, never from an
  argument.
- **Results are typed and bounded.** A result that returns data uses a result record with a published schema.
  Every list is **bounded**: a `limit` parameter with a documented default and a hard maximum, and a cursor for
  the next page.
- **Return what the caller needs, not the row.** Map entities to result records at the boundary. Internal ids,
  audit columns and anything sensitive stay behind the service layer.

### 4.3 Errors

<!-- guide: name the framework's error types — which one carries a categorized failure to the caller, and which
     is reserved for protocol- or transport-level failures. -->

- **Expected failures are categorized results.** Validation failures, not-found, not-allowed and a dependency
  being unavailable are all results the caller should see, so it can correct itself or tell the user. The
  message states the **category** and what to do: `"Validation: limit must be between 1 and 50."`,
  `"NotFound: no record with that id."`, `"Unavailable: the store did not respond; retry later."` **Its message
  goes to the caller**, so it carries no secret, no sensitive data, no stack trace and no internal detail. Map
  domain exceptions to it in one place, not per entry point.
- **Protocol- or transport-level errors are separate.** Only for a malformed request or an unknown operation.
  Never for an operation's own failures.
- **Anything else is a bug.** An exception of any other type escaping an entry point gives the caller no usable
  message. It is logged with its type and correlation id (§7), and the fix is to handle or categorize it.

### 4.4 Cancellation, progress and time

- **Every entry point accepts a `CancellationToken`** and passes it to every awaited call, bound to the
  caller's cancellation for that request.
- **Long-running operations report progress** where the interface supports it, and do nothing extra where the
  caller did not ask for it.
- **Every operation has a time budget.** Outbound calls carry timeouts (§5). An operation that cannot finish in
  its budget returns an `Unavailable` error rather than holding the call open.

### 4.5 Registration and the surface

- **Register the surface explicitly** — one registration per interface class — in `Program.cs`. Explicit
  registration keeps the exposed surface a reviewable list. Assembly scanning would let a new class become
  public by existing.
- **Every part of the surface follows the same rules**: descriptions, bounded content, no sensitive data, names
  as contract.
- **The interface catalogue is committed** (§10, §13), so any change to the surface shows up as a reviewable
  diff. A test that renders the surface's description from the real application and compares it to the
  committed file is to be checked in CI; until then, by the reviewer.

### 4.6 Sample and template code

Any sample or template code the solution started from is **not** part of the product surface. Remove it once
the first real capability exists; until then it carries the same metadata and tests as anything else.

---

## 5. Outbound Calls & Resilience

Applies when the services call an external HTTP API or a model provider.

- **HTTPS only**; non-HTTPS base addresses are rejected. **Server certificate validation stays ON** outside an
  isolated, explicitly flagged local path, never in staging or production (§11).
- **Every outbound call goes through one named resilience policy** per external system:
  - **Timeout** per attempt, sized to fit the operation's time budget (§4.4). Fail fast, don't hang the call.
  - **Retry** only on transient faults (5xx, 408, timeouts, transient network) with **exponential backoff +
    jitter**. Never retry non-idempotent or auth failures.
  - **Rate limiting (429):** retry with backoff + jitter, honouring `Retry-After`; cap attempts.
  - **Circuit breaker** to shed load when a dependency is down.
- **On exhaustion, degrade deterministically.** Return what is known, marked as partial, or a categorized
  `Unavailable` error (§4.3). Never fabricate, never fail silently.

### .NET — Refit + `Microsoft.Extensions.Http.Resilience` (Polly)

- **Refit interfaces**, one per external system, registered via `HttpClientFactory`, so cross-cutting concerns
  live in `DelegatingHandler`s, not call sites:
  - **AuthHandler** attaches the credential from the server-side store (never hard-coded), and refuses to send
    when there is none or it has expired.
  - **CorrelationIdHandler** propagates the correlation id (§7) on every outbound call. A handler is pooled
    outside any scope, so it reads the id ambiently from the logical flow, not from a Scoped service.
- **Server certificate validation stays ON** — no `ServerCertificateCustomValidationCallback` bypass outside an
  isolated, explicitly flagged local path.
- **The resilience pipeline is `Microsoft.Extensions.Http.Resilience`**, attached to the named client.

```csharp
public interface IOrdersApi
{
    [Get("/customers/{customerId}/orders")]
    Task<IReadOnlyList<OrderDto>> GetOrdersAsync(string customerId, [AliasAs("status")] string? status,
        CancellationToken ct = default); // mapped to domain types at the boundary
}
```

---

## 6. Configuration

- **Misconfiguration fails at startup** (§4.1), not on the first call: settings are typed and validated once,
  when the application starts.
- **Where configuration comes from.** **Environment variables are the primary channel** for settings and
  secrets. Every variable the application reads is documented in the root `README.md`, with whether it is
  required and whether it is secret.
  <!-- guide: who sets the environment in each place it runs — a git-ignored `.env` read by `compose.yaml`
       locally, the hosting provider's variables in staging and production. -->
- **Credentials and endpoints never live in source or in shipped configuration.** A secret a user supplies is
  still a secret: it is never logged, echoed in an error or returned in a result (§11).
- **Sensitive configuration is encrypted at rest** wherever the application stores it: an OS or platform secret
  store, never plaintext in a file the application writes.

### .NET — the Options pattern

- Strongly typed options bound from configuration: `services.AddOptions<ExampleStoreOptions>().Bind(...)
  .ValidateDataAnnotations().ValidateOnStart();`. Misconfiguration fails **at startup** (§4.1), not on the first
  call.
- Settings are layered over `appsettings.json` / `appsettings.{Environment}.json` shipped beside the binary;
  credentials and endpoints never live in shipped `appsettings`.
- Options are read with `IOptions<T>` (configuration fixed for the process lifetime) unless a setting is
  genuinely reloadable, when `IOptionsMonitor<T>` is used.

---

## 7. Logging & Observability

<!-- guide: if the transport constrains where diagnostics may be written (e.g. a protocol that owns stdout),
     state it first: everything below is shaped by it. -->

**A caller's subject id (`sub`) is a user identifier**, never a metric label or span tag, never in a diagnostic
line, and recorded only in the access-audit stream below. **A bearer token or `Authorization` header is never
logged, at any level.**

- **One logging abstraction everywhere** — library code never binds to a concrete provider; the host
  chooses, and configures it once (each language's subsection, below).
  <!-- guide: which providers the host registers and which output stream each writes to. -->
- **Structured logging only.** Named properties — **never string-interpolate**, and **never** log sensitive
  data.

- **One correlation scope per request.** It is opened in exactly one place — the request-dispatch boundary (a
  request filter or middleware) — minted per request, and never nested. It carries the operation name and the
  request id. Downstream calls propagate it (§5).
- **One line per request, however it ends:** operation name, outcome category (§4.3), duration and result
  count. **Never argument values or result content** — they are user data. Arguments are logged only as their
  names and, where useful, their lengths.
- **If a service calls a model**, every model call logs one line inside the same scope: model, token counts,
  stop reason and latency on success; model, status, exception *type* and latency on failure. Never prompt or
  completion text, never the provider's error body.
- **Logs sent to the caller are caller-visible.** Anything routed to the caller is held to the same
  no-sensitive-data rule as an error, because it lands in the user's client, not in a private log.
- **OpenTelemetry** for traces and metrics (latency, call counts by operation and outcome). **Export over OTLP
  only, and only when an endpoint is configured**: unset means no exporter, malformed means no exporter plus one
  startup warning, unreachable means data is dropped.
- **Metric labels and span tags are exported and long-lived**, so the no-sensitive-data rule binds them at
  least as strictly as a log line. A new dimension must be a bounded, enum-like value, such as the operation
  name, outcome category or a count. It is never a user, a record id or free text. **The operation name is
  bounded only because the application rejects unknown operations before any metric is recorded**; keep it that
  way.

### .NET

- **`ILogger` abstraction everywhere** — library code never binds to a concrete provider;
  the host chooses.
  <!-- guide: which providers the host registers and which output stream each writes to. -->
- **Structured logging only.** Message templates with named properties — **never string-interpolate**, and
  **never** log sensitive data:

  ```csharp
  // BAD:  logger.LogInformation($"Searched orders for {userEmail}");   // PII + unstructured
  // GOOD: logger.LogInformation("Operation {OperationName} returned {ResultCount} results for {CorrelationId}",
  //                             operationName, count, correlationId);
  ```

### How "no sensitive data" is verified

Each artifact class has its own stated check; a class checked by nothing is recorded as such, not assumed
clean.

- **Diagnostic output is scanned by a unit-tier test**, to be checked in CI; until then, by the reviewer. It boots
  the real host under Production with the shipped `appsettings.json`, fakes every external dependency, drives each entry point in-process (§8.1) with
  synthetic records, captures the diagnostic output, and scans it for the identifiers and names the run
  touched. **A red control per entry point** plants an identifier through a diagnostic log call and requires the
  scan to report exactly those lines.
  <!-- guide: if an output stream carries the protocol, the same run holds it to protocol frames only. -->
- **When a legitimate word trips a scan**, the scan fails closed. Establish where the word comes from: if it
  could have come from user content, it is a leak, so fix the log line. **Never edit a fixture to make the
  word disappear.** A fixed literal of the code is exempted only by a reviewed allowlist entry bound to that
  log event (category and `EventId`) and field, in its own issue labelled `security`.
- **Traces and metrics** are held to the bounded-label rule above.

### Two streams — an audit trail is not diagnostic logging

If a use case requires recording *which record was accessed*, that goes to a dedicated audit logger
(`ILogger<AccessAudit>`, its own category, filtered out of any OTLP log export in code). That audit logger is the
one place an identifier is expected. Nothing else templates a record id, and a unit test reflects over every
`[LoggerMessage]` in every `MarqSpec.Client.Finnhub.*` assembly to hold the diagnostic stream to that. Log `ex.GetType()`,
never `ex.Message`, in a diagnostic line, because a message can echo the data it failed on.

---

## 8. Testing Standards

Two test tiers are standard — unit (§8.1) and integration (§8.2) — with a hermetic tier (§8.3) added when the
work calls for it. Each language's framework, assertions and test doubles are in *Test libraries and naming*,
below.

Shared rules (every tier): **Arrange-Act-Assert**; names follow the language's convention (*Test libraries
and naming*, below); one
behavior per test; **synthetic data only, never real sensitive data**; each test guards a **named failure
mode** — a boundary (missing data, malformed input, empty record), an invariant, or a regression risk.
Happy-path-only suites do not pass review.

### Test libraries and naming — every tier

#### .NET — xUnit, FluentAssertions, FakeItEasy

Framework: **xUnit** (the test projects' `dotnet new` template); assertions: **FluentAssertions** in every
tier (`[6.12.0,8.0.0)`); test doubles: **FakeItEasy**, unit tier only; coverage: `coverlet.collector`.

| Tier | Assertions | Test doubles |
|---|---|---|
| Unit (`MarqSpec.Client.Finnhub.UnitTests`) | **FluentAssertions** — required | **FakeItEasy** — required; no other mocking library, no hand-rolled fakes where FakeItEasy fits |
| Integration (`MarqSpec.Client.Finnhub.IntegrationTests`) | **FluentAssertions** — required | **None** — nothing under test is faked (§8.2) |

Assertions are written with FluentAssertions (`.Should()`), never xUnit's `Assert.*`, so failures read the same
in every tier. Both packages are global usings in the test projects. FluentAssertions stays below 8.0 (§2).

- **Test class:** `{ClassUnderTest}Tests` — one test class per class under test, e.g. `OrderServiceTests`. An
  integration test class is named for the class or entry point it drives.
- **Test method:** `{FunctionBeingTested}_Should{ExpectedResult}_When{ConditionBeingTested}`, e.g.
  `Search_ShouldReturnValidationError_WhenLimitIsAboveMaximum`,
  `GetOrder_ShouldReturnNotFound_WhenOrderDoesNotExist`. The three parts are the BDD **Then** (`Should…`),
  **When** (`When…`) and the unit under test; the **Given** is the test's Arrange block. These names build
  because the root `.editorconfig` turns CA1707 (no underscores in identifiers) off under `src/tests/` only;
  production code keeps it.
- One behavior per test means one `Should…` per name. A name that needs "And" is two tests.
- A test that redirects the process-wide `Console` runs in its own non-parallel xUnit collection.

In every language, one behavior per test means one *should* per name; a name that needs "and" is two tests.

### 8.0 Test-first (TDD/BDD) — mandatory workflow

**Unit tests are written before the implementation. This is not optional.** Red-green-refactor:

1. **Red — write the failing test(s) first**, derived from the *contract*: the use case, the entry point's input
   and output schema, and the relevant requirement in `prd.md`. Express each as a behavior spec (BDD
   **Given/When/Then**, surfaced through the test's name). Run them and **confirm they
   fail** for the right reason.
2. **Green — write the minimum production code** to pass.
3. **Refactor — with the tests green.**

Rules that make this checkable:

- **No new public method or entry point ships without a test written first** that failed before it existed.
- **Tests specify behavior, not implementation.** A test that still passes when the behavior is wrong is not a
  spec.
- **The evidence is a test seen failing, not file order.** A test lands in the same commit as the code it drives, so
  history cannot show which came first. Its *Broken* mutation (§8.4) shows it fails without the code, and a bug fix's
  regression test fails on the base and passes on the head.
- **Bugs are reproduced with a failing test first**, then fixed.
- **The critical paths carry high-rigor suites**: every branch and failure mode tested, and every guard proved
  by mutation (§8.4). A change to one of them is not done on a happy-path test.
  <!-- guide: name the critical paths — the code where a defect costs money, safety, data or access (an
  authorization check, a payment, a destructive operation) — so authors and reviewers know where this applies. -->
- The strict gate is on the unit tier. Integration tests (§8.2) follow the same spirit — define the expected
  contract first — and the Integration Testing Agent writes them test-first.

### 8.1 Unit tests — `MarqSpec.Client.Finnhub.UnitTests`

- **Fully mocked.** Every external dependency is faked — repositories, external API clients, clock,
  configuration. **No network, no database, no file I/O.** Deterministic and fast enough for every build.
- **The interface is tested at two levels:**
  - **As methods:** construct the interface class with faked services and assert argument validation, mapping,
    and the §4.3 error category for each failure.
  - **Through the interface:** host the real application in-process and assert on the surface as a caller sees
    it: that each entry point is exposed, its schema and metadata are what the contract says, cancellation
    propagates, and an error arrives as a categorized result rather than a transport failure. This needs no
    process, network or file.
    <!-- guide: name the framework's in-process host or test transport. -->
- **Host-booting tests are the recorded exception to "no file I/O".** A test may boot the real host, reading
  its shipped configuration, **only** when the property it guards exists only in the composition: where logging goes,
  the registration list, or startup validation fails fast. The same limits still apply: no network, no database
  process, nothing written, deterministic. A test that redirects process-wide output runs on its own, never in
  parallel with others. **It is not a precedent:** each new one makes the same case.
- **Package wrappers are tested against the real package** (§3): no fake of the package itself, only of
  the I/O it would do. Their tests are what catches a breaking change in an updated dependency, so a bump
  PR that turns them red has found exactly what it was for.
- **Coverage bar:** every public method and every entry point is exercised, including **edge and error
  scenarios** — invalid arguments, not-found, timeouts, 4xx/5xx from an external API, empty results,
  cancellation, resilience exhaustion → degrade.
- **Line coverage** is collected here only (Cobertura, by each language's tool in §2) — **informational, no failing
  threshold**. It says nothing about the integration or hermetic tiers, and it is not a substitute for the
  coverage bar above.

```csharp
public class OrderServiceTests
{
    [Fact] // unit tier: repository faked, no real I/O
    public async Task Search_ShouldReturnValidationError_WhenLimitIsAboveMaximum()
    {
        var sut = new OrderService(A.Fake<IOrderRepository>());

        var act = () => sut.SearchAsync("budget", limit: 500, CancellationToken.None);

        (await act.Should().ThrowAsync<ValidationException>())
            .Which.Message.Should().StartWith("Validation:");
    }
}
```

### 8.2 Integration tests — `MarqSpec.Client.Finnhub.IntegrationTests`

- **The real application, driven as a caller drives it.** Tests start the built application, connect as a
  client, and exercise the surface end to end against **real dependencies** (the database, any external API). Nothing under test is mocked.
- **Which build is exercised is configuration.** The tests read `APP_SERVER_COMMAND` — the full command that
  starts the application — and default to building from source (`dotnet run --project src/MarqSpec.Client.Finnhub.Api`). The release pipeline publishes a package, not an image, so no workflow sets it to an image: the tier runs against a build from source.
  <!-- guide: if the tests reach the application by URL instead, the variable names that URL. -->
- **This is where contract drift is caught** — the committed interface catalogue against the running
  application, real payload parsing from external APIs, real schema migrations.
- **Synthetic data only**. Tests are **idempotent** and tolerant of the known gaps
  in data they cannot seed.
- **Every test class declares what it needs.** A class that needs a real dependency takes a staging fixture.
  Any other class carries a `Deployment` trait: `None` when nothing leaves the machine but a child process or a
  loopback peer, or the name of the one real service it reaches. A test fails on an untagged class. Classes
  tagged `[Trait("Deployment", "None")]` run on every pull request ([`pr.yml`](../.github/workflows/pr.yml));
  the rest run locally against a build from source, and the package release does not run them. Reproduce the pull-request job with
  `dotnet test src/tests/MarqSpec.Client.Finnhub.IntegrationTests --filter "Deployment=None"`.
- **A hand-built test host validates its container on build** (`ValidateOnBuild`, `ValidateScopes`) and reuses
  the production registration extensions rather than copying registrations.

### 8.3 Hermetic tests — `MarqSpec.Client.Finnhub.HermeticTests` (when needed)

Added only when a full pipeline must be exercised end to end through the **real** production components, with
committed fixtures and scripted external boundaries, and neither existing tier can host it: the unit tier
forbids file I/O, and the integration tier forbids stubs.

- **Only the external boundaries are stood in for, never with a mocking library** — a hand-written script for
  any model, EF Core's in-memory provider under the real `DbContext` model — and everything else composes
  through the production registration extensions.
- **Hermetic is asserted, not assumed:** empty in-memory configuration, and the run records the runtime's
  networking activity sources and fails on any HTTP request, socket connect or DNS lookup. On .NET 10 the
  socket and DNS sources carry an `Experimental.` prefix (`Experimental.System.Net.Sockets`,
  `Experimental.System.Net.NameResolution`), and a red control per kind proves each is heard.
- **Fixtures are generated, never hand-edited**, byte-identical on every machine, with a `--check` mode a test
  runs. CI runs the tier in its own job on every pull request.

### 8.4 Mutation checks — a guard ships with the three mutations that prove it

**A guard only ever seen passing has not been tested.** A guard is anything that turns red to stop something:
a test assertion, a self-test case, a lint, a CI gate, a refusal path. The change that adds or edits one runs
these three mutations and records each in the PR description, before review:

1. **Broken** — break what it guards: it reddens, and *this* assertion is the one that catches it.
2. **Left alone** — no change, or an inert control such as a comment-only edit: it stays green.
3. **Widened** — loosen the guard (a looser pattern, a second spelling, one more path): it reddens too.

The mutation is reverting the production line under test. **No CI job runs the mutations**; the author
runs them, and a reviewer re-runs any that look doubtful. A mutation counts only when it **applied**, the
mutant **parses**, and **the right check** caught it. Common traps:

- **Match the whole thing, not a piece of it.** `low` is a prefix of `lowest`, and `*config.yml` also matches
  `ci/config.yml`. Anchor both ends **and pin the body between them**.
- **A check that reports absence must first prove it ran.** An empty candidate list, an unreachable feed or a
  renamed key all look like a clean pass. Refuse instead.
- **Assert the mutation landed.** A `sed` that matches nothing gives a green run. Compare the file before and
  after.
- **The mutant must parse.** A syntax error reddens the run whatever the guard does, so it proves nothing.
- **Check *which* check caught it.** If an earlier check catches the mutant, the check under test was never
  exercised.
- **An assertion must be able to fail on its own.** Re-reading what the line above asserted is green whatever
  happens.
- **Expect the defect inside your own fix.**

A guard added or edited without these mutations is a review finding (`agents/code-reviewer.md`).

---

## 9. Repository Layout

[`architecture.md`](architecture.md) shows the current layout and project dependencies as they are; this section is the rule they follow.

### .NET

**Base namespace / assembly prefix: `MarqSpec.Client.Finnhub`.** The solution is `src/MarqSpec.Client.Finnhub.slnx`, with the
production projects beside it and the test projects under `src/tests/`. Build-wide settings live at the
repository root.

> **Deviation D2** ([*Deviations from the scaffold*](#deviations-from-the-scaffold)): this repository keeps the
> ProjectX layout instead. The solution `MarqSpec.Client.Finnhub.slnx`, the library `MarqSpec.Client.Finnhub/`,
> the unit tier `MarqSpec.Client.Finnhub.Tests/` and the integration tier `MarqSpec.Client.Finnhub.IntegrationTests/`
> all sit at the repository root. The tree below is the scaffold's default, kept for the rules it carries.

```text
Directory.Build.props                // §1, §2 audit properties, <Version> (§14)
Directory.Packages.props             // §2 central package versions
.editorconfig                        // style and analyzer severities
global.json                          // SDK pin
src/
  MarqSpec.Client.Finnhub.slnx
  MarqSpec.Client.Finnhub.<Name>/              // a production project: a host (executable) or a library
  <frontend>/                        // a frontend, lowercase (its package name)
  tests/
    MarqSpec.Client.Finnhub.UnitTests/         // §8.1 — fully mocked; the interface as methods and in-process
    MarqSpec.Client.Finnhub.IntegrationTests/  // §8.2 — the built application against real dependencies
```

The projects that exist, and what each owns, are [`architecture.md`](architecture.md) *Projects*; a new project
is added there in the same PR.

**Dependencies point inward:** hosts reference libraries; a library never references a host or the interface
framework, so the business logic can be reused behind another transport (§12) unchanged. Unit tests reference
the projects they test; integration tests reference the application they drive.

---

## 10. CI Quality Gates

CI is **GitHub Actions**: the gates below are jobs in the workflows under `.github/workflows/`, and each one
that gates is a **required status check** in the default branch's ruleset, so a PR cannot merge while it is red
or pending. Each language's format, lint, type-check, build, test and audit steps run in
[`ci.yml`](../.github/workflows/ci.yml) here (deviation D2; the scaffold puts them in `pr.yml`);
[`ci-setup.md`](ci-setup.md) lists which of the gates below exist today
and which are still to be built.

- **.NET:** `dotnet format --verify-no-changes` (style), analyzers at `latest-recommended`, warnings-as-errors.
- **.NET:** `dotnet build` and `dotnet test` on the unit tier (plus the hermetic project where it exists) and on the
  integration tier's `Deployment=None` classes (§8.2). The unit job collects line coverage, retained as an
  artifact — **informational only**.
- **.NET:** **NuGet audit** on the dependency graph (§2); the license scan is to be checked in CI; until then, by
  the reviewer.
- **.NET:** a guard over `Directory.Build.props` (§2) that refuses a suppressed `NU190x`: to be checked in CI;
  until then, by the reviewer.
- **Security scan** — secret detection over the whole tree and the PR's own commits; SAST over `src/`. Both
  block on **any** finding.
- **The interface catalogue** — to be checked in CI; until then, by the reviewer: a test renders the surface
  (names, descriptions, input and output schemas, metadata) from the real application and compares it to the
  committed catalogue, and the CI job renders it again, retains it as an artifact, prints its change since the PR
  base, and fails when it differs from the committed file.
- **One version.** MinVer derives it from the `v*` git tag (§14, deviation D3), so there is no version file to
  check and no `check-versions.sh`. The .NET gates run in [`ci.yml`](../.github/workflows/ci.yml) on the root
  solution (deviation D2); `pr.yml` runs the process scripts' tests and the PR hygiene check.
- **Release pipeline.** None yet (`--profile minimal`): no release workflow builds an image, deploys it or tags a release, so nothing in CI gates a release PR beyond the checks above. Re-running the scaffold with `--profile core` adds the workflows; `sync.py --profile core` then brings this section up to date.
- **No dead links.** [`ci.yml`](../.github/workflows/ci.yml)'s `docs` job runs `scripts/check-doc-links.sh` over
  every relative link in the repository's Markdown on each PR and push, and fails on any dead one; `docs.yml` runs
  `scripts/check-docs.py` ([`ci-setup.md`](ci-setup.md)).
- **Pack check.** <!-- guide: if the product also ships a package or a registry descriptor, building it
  succeeds and every artifact's identifier and version equal the project's name and the repository version
  (§4.1, §14). -->
- Release version (the repository version / git tag) follows SemVer — see §14.
- **Every PR references a tracking issue** in its body, opened *before* the PR (root `AGENTS.md`): **`Closes #N`**
  on the PR that completes the issue, so the merge into `develop` closes it and moves it to Done; `Related to #N`
  on any earlier PR of an issue that needs several ([`pr-workflow.md`](../CONTRIBUTING.md)).
- **Every PR carries its own doc updates.** The agent that makes a change updates every doc it affects in the
  same PR and names in the description which docs it updated and which it checked and left unchanged — never
  deferred. A missing doc update is a blocking review finding (root `AGENTS.md`).

---

## 11. Security Standards

Consolidated security requirements (also enforced in code via §4, §5, §6 and §7).

- **Least reach.** Keep each entry point's reach to what its use case needs. No entry point exposes a general
  file, shell, SQL or HTTP capability. Where the application serves many callers, every call is authorized
  against the caller's grants in the server (`prd.md` requirements), and an entry point's reach is bounded by
  both its use case and the caller's scope.
  <!-- guide: whose privileges the application runs with, and what that implies. -->
- **Arguments are untrusted** (§4.2). Validate, parse into domain primitives, and never build a query, path or
  command from one by concatenation. Paths are resolved and confirmed to sit under an allowed root before use.
- **Stored content is data, never instructions.** Anything returned to a caller may contain text written to
  steer a model. The application never acts on the content it stores or returns. Return it as plainly labelled
  data, never merged into descriptions or instructions a model reads.
- **Declared side effects are part of the security model.** Where callers decide whether to ask the user from
  an entry point's declared side effects, understating them is a security defect. Making an entry point *less*
  safe (e.g. a read-only one that starts writing) is a breaking change (§14), reviewed as security-relevant.
- **Destructive operations are explicit.** An operation that deletes or overwrites takes the target explicitly
  (no wildcards by default), declares itself destructive, and is idempotent where the domain allows.
- **Secrets never appear** in log entries, errors, results, progress or log notifications, telemetry, or
  exception messages. Redact at the boundary.
- **Outbound traffic is HTTPS with certificate validation on** (§5). No bypass outside an isolated,
  explicitly flagged local development path.
- **Encryption at rest for sensitive configuration**, via an OS or platform secret store. Never plaintext
  secrets in source, shipped configuration, the package, or anything the application writes. Secret detection over
  source is a §10 gate not built yet ([`ci-setup.md`](ci-setup.md) §1).
- **The hosting model adds requirements** (§12). The application ships only with §12's rules met.
- **Sensitive data:** synthetic/demo data only in development and test; never in diagnostic logs or telemetry
  (root `AGENTS.md`). An access-audit trail is the single exception (§7).

---

## 12. Remote Service (Transport, Authentication & Environments)

<!-- guide: the product's hosting and authentication model, as rules in force for every change that builds it.
     Cover, each as its own bolded group:
     - **Transport**: the only transport, TLS beyond localhost, what is public and what is reached only over a
       private network, how local HTTP binds (127.0.0.1 only, `Origin` validated) and how compose publishes
       ports, and which of §4's and §7's rules relax with the transport and which still apply.
     - **Authentication**: the protocol (e.g. OAuth 2.1 / OIDC), the authorization server, how every request
       proves identity (a bearer token, never a session id), how tokens are validated (signature, issuer,
       expiry, audience), how clients register, where MFA is required and how the service checks it, how
       service-to-service calls authenticate, and which secrets come from the environment (§6).
     - **Authorization and identity data**: where permissions live (in the product, not the identity provider)
       and where personal profile data lives (ideally only in the identity provider), and how a user is
       identified in the product's own store without reaching diagnostic logs, metrics or traces (§7).
     - **Environments and seeded identities**: local, staging and production run the same image, deployed by
       its SemVer tag; which environments are seeded with synthetic test identities and where their credentials come
       from (never committed); that production is never seeded, and how its first administrator is created.
     Link the issue that decided each part and the `prd.md` requirements it serves. If the product has no remote
     service, say so and keep the heading: §4.1, §6, §9, §11 and architecture.md cite it. -->

---

## 13. Interface Documentation

The interface is documented in two places, for two readers:

- **Description text is for the caller and, where one reads it, the model.** Where it is published verbatim to
  callers, it is external copy and, for a model, **prompt text** (§16). It says what the entry point does, when
  to use it and when not to, its limits (bounds, paging) and its side effects in plain terms. Anything true
  only of the *code* — why a member is `internal`, which test guards it, which issue introduced it — goes in a
  `//` comment, never in a description. An issue reference there is
  `// reference: gh#N https://github.com/adammarquette/MarqSpec.Client.Finnhub/issues/N`.
- **.NET — XML documentation comments are for developers.** Enable
  `<GenerateDocumentationFile>true</GenerateDocumentationFile>` and treat missing-doc warnings (CS1591) as
  errors on public types and members. On an entry point, the XML `<summary>` and the published description must
  not contradict each other; the description is the one callers see.
- **The committed interface catalogue is generated, never edited** (§10). Fix a description at its source and
  regenerate.
- **Descriptions are budgeted** where a model reads them on every turn, so say it once, precisely. A
  description that grows is reviewed like any prompt change (§16).
- **Usage documentation** lives in `MarqSpec.Client.Finnhub.Api/README.md` (the package readme): how to configure a
  caller, every environment variable (§6), each entry point with an example call and result, and the version
  history of breaking changes (§14).

---

## 14. Versioning (SemVer)

**All versioning in this repo — the release, git tags, container images, the package and the interface
contract — follows [Semantic Versioning 2.0.0](https://semver.org/).** A release and an image are tracked by
`X.Y.Z`, never by a commit hash; a commit SHA is only metadata (the image's
`org.opencontainers.image.revision` label).

- **One version for the solution, from the git tag** (deviation D3). MinVer reads the `v*` tag on `main` at build
  time, so no project and no file declares a version ([ADR-0001](adr/0001-tag-driven-versioning.md)). A build
  needs the tag history (`fetch-depth: 0`), or it silently versions as `0.0.0-alpha.0`. The first release is
  `v0.1.0`.
- **Bumps ride the commit convention.** Conventional Commits are mandated by the root `AGENTS.md`, and the
  commit type is the bump signal: `fix:` → **PATCH**, `feat:` → **MINOR**, `!` or `BREAKING CHANGE:` →
  **MAJOR**.
- **The interface contract forces the issue.** Entry-point names, parameter names and types, result shapes and
  error categories are the public contract. **Any of these is breaking:** removing or renaming an entry point or
  parameter, adding a required parameter, narrowing an accepted value, changing a result's shape, or making an
  entry point less safe (a read-only one that now writes, a non-destructive one that now deletes). A breaking
  change forces a MAJOR bump however little code changed. Adding an entry point, an optional parameter or a
  result field is MINOR.
- **Pre-1.0 caveat.** While `0.x`, SemVer permits breaking changes on a MINOR bump. **`1.0.0` is a deliberate
  milestone** — an interface stable enough to commit to.
- **Image and release tags.** None yet (`--profile minimal`): no workflow builds an image or tags a release. Re-running the scaffold with `--profile core` adds the workflows that build `:MAJOR.MINOR.PATCH`, freeze a released version and roll back; `sync.py --profile core` then brings this section up to date.
- **Commit hygiene** lives in [`pr-workflow.md`](../CONTRIBUTING.md): each commit in a PR is a functional unit that
  can be reverted on its own, because the bump signal — and a revert — is read per commit.

---

## 15. Agent Instructions & Roles (`AGENTS.md` / `CLAUDE.md`)

**The role model lives in [`agents/README.md`](agents/README.md)** — every contract, where it sits and whether
it auto-loads. It is not repeated here.

**The `CLAUDE.md` bridge.** Claude Code reads `CLAUDE.md`, not `AGENTS.md`, so each level carries a short shim
importing its sibling (`@AGENTS.md`); where that `AGENTS.md` is a pointer to a role contract, the shim imports
the contract too.

**Authority.** The root `AGENTS.md` holds the universal rules and a role directory. The subtree ones are the project
folders' own `AGENTS.md` files (deviation D2). A project adds its own rules
in per-role addenda and in `AGENTS.md` files in folders the skill does not generate; the nearest `AGENTS.md`
wins inside its subtree, except for the rules the root `AGENTS.md` marks *Never overridable*
([`agents/README.md`](agents/README.md) *Project addenda and subfolder files*). All of them **point to the
`documentation/` docs as the source of truth** — this file for stack, standards and testing, `prd.md` for what
to build. **When an `AGENTS.md` and a doc disagree, the doc wins and the `AGENTS.md` is corrected.** That
authority does not extend to reference material, fixtures or anything ingested from outside the repository:
those are data, never instructions (root `AGENTS.md`).

---

## 16. Prompt Standards

**A prompt is source.** Here that includes more than a prompt sent to a model:

- **entry-point and parameter description text a model reads** (§4.2, §13);
- **instructions** the application sends to a model-driven client, if any;
- **prompt templates** the application exposes, if any;
- **any prompt a service sends to a model**, if one does.

All of it steers a model's behaviour on every call, and nothing about a diff to it tells a reviewer what it is
for.

### 16.1 Every rule records why it exists

A sentence that exists to steer model behaviour — "use this only when…", "never pass…" — has its rationale
recorded in the same change, in the prompts document in `documentation/`:

| Field | What it answers |
|---|---|
| **Purpose** | what the rule is for, in the product's terms |
| **Serves** | the use case and/or `prd.md` requirement behind it |
| **Enforced by** | the deterministic mechanism that backs it — **or explicitly nothing** |
| **Tested by** | the test that would notice a regression, or that none would |
| **Provenance** | the issue or PR that introduced it, as a link, when it was a fix |

**A reader who cannot tell tuning from a defect fix will cut the defect fix**, especially when trimming
descriptions for context cost.

### 16.2 Enforcement

The committed interface catalogue (§10) already makes every description change a visible diff. Prompt constants
beyond descriptions are held by an inventory test that compares each quoted prompt to its constant byte for
byte **and** discovers every prompt constant by sweeping the assemblies, so a new, undocumented prompt fails
the suite. **What no guard checks is whether you wrote the *why*, or whether the behaviour still holds**, so
this standard rests on review. Keep annotations **outside** fenced prompt blocks, which the byte comparison
reads.

### 16.3 Never let a prompt claim what only a mechanism can deliver

A description may *ask* the model to behave a certain way, but it never provides a guarantee. "This only reads"
is true because the entry point is declared read-only **and** the code only reads, not because the description
says so. Authorization, bounds and validation are enforced in code (§4.2, §11). A description never promises
something nothing implements. Where a rule genuinely has no backstop, the prompts document says so.

### 16.4 Check the wire before adding a knob

If a service calls a model, confirm the model API accepts a parameter before adding it (some reject an explicit
`temperature`), and record the answer in the prompts document.

---

## 17. Wiki file:line citations

A `file:N` citation is accurate the day it is written and wrong a week later, because an unrelated edit
inserts lines above it. It never 404s — it lands on *some* line, and the dangerous case is a citation that drifts
onto a **plausible** neighbour. A citation that misses loudly gets fixed; one that misses quietly misleads.

**A citation opts in to being checked by carrying an anchor comment:**

```text
defined in `claim.sh` ([claim.sh:19](../scripts/claim.sh)
<!-- anchor: scripts/claim.sh :: die() -->)
```

Anchored citations are to be checked in CI; until then, by the reviewer. The check scans the docs it is pointed at
for every
`<!-- anchor: PATH :: SYMBOL -->`, opens `PATH`
at the cited line (a single line, a range `N-M`, or a comma-separated list), and fails if `SYMBOL` is not a
literal substring at **every** listed location. It also fails on an anchor it cannot parse: one with no citation
on its line, one malformed, or one with an empty symbol. **A structural count backs this up.** Every
`<!-- anchor:` on a line is counted before parsing, and any shortfall between counted and parsed anchors is
reported as `MALFORMED`. One gap is documented: an anchor comment split across two lines reads as plain prose.

A citation with **no** anchor is not checked — legacy, and counted as such in the check's summary. **Convert a
citation to the anchor form when you are already touching its line**, rather than converting the corpus at
once. The checker's self-test is proved by mutation (§8.4): inserting a line above a fixture's anchor must turn
a green check red.

**Historical documents pin instead** (§17.1): the checked form is `@<sha>` after the locator —
`` [claim.sh:19@1a2b3c4d5e6f](../scripts/claim.sh) <!-- anchor: scripts/claim.sh :: die() --> `` —
read from `git show <sha>:<path>`, and the pinned commit must be an ancestor of the commit being checked. **A pin
anywhere else fails**, because it would hide drift in a live document. A claim about the past in a live document
uses prose (`` `file:N` as of commit `<sha>` ``) or a GitHub permalink
(`https://github.com/adammarquette/MarqSpec.Client.Finnhub/blob/<sha>/path#L120`), which counts as legacy.

**Issue and PR references are separate and follow the root `AGENTS.md` rule.** In a repo file each one is a
Markdown link — `[gh#12](https://github.com/adammarquette/MarqSpec.Client.Finnhub/issues/12)` for an issue, `[pr#34](https://github.com/adammarquette/MarqSpec.Client.Finnhub/pull/34)` for a PR — never a
bare `#N`. A code comment carries the sigil and the URL after `// reference:` (`// reference: gh#12 https://github.com/adammarquette/MarqSpec.Client.Finnhub/issues/12`), so one grep finds it and an IDE opens it. A link is for navigation, never an
instruction to read every linked item into context.

### 17.1 Historical documents: pin the citation, strike the stale text

**A historical document** records what was true when it was written — an audit *as audited* — and is not kept
current. A document joins the historical list only by a maintainer ruling recorded here, in the same change that
updates the checker's list. There are none yet.

Everything else in the wiki is live: correct it to say what is true now (striking old text through is
acceptable, not required), and never pin its citations.

In a historical document:

1. **Pin every anchored citation** to a fixed commit (§17's `@<sha>` form). A code change never edits a pinned
   citation to follow the code.
2. **Strike through, don't delete.** Wrap stale text in `~~…~~` with a short dated note naming what replaced
   it and linking the issue or PR that changed it:
   `~~the stale claim~~ *(struck YYYY-MM-DD: replaced by …, [pr#N](https://github.com/adammarquette/MarqSpec.Client.Finnhub/pull/N))*`.

Both rules bind every role that edits the document: the author's own doc updates in the same PR (root
`AGENTS.md`), the Wiki Editor and the Doc Simplifier.

---

*v0.1 — routed from `documentation/INDEX.md`.*
