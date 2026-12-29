# Documentation

**This directory is authoritative. Do not read it wholesale.** Find the document you need here, open **the
section you need**, and stop. `R-#`, ADR numbers and `gh#N` are the symbol table — resolve symbols on demand,
the way a compiler does, rather than loading every source file.

Sizes are approximate tokens, so a reader can see what a read costs before paying for it. **Keep them roughly
accurate** — a size column nobody updates is worse than none, because it is trusted.

## Start here

| Document | ~tok | Read it when |
|---|---|---|
| [`prd.md`](prd.md) | 1k | You need to know **what is required**, or you are citing an `R-#`. Ids are stable and never renumbered. |
| [`architecture.md`](architecture.md) | 1k | Before changing the shape — the news path, the quote path, the websocket, auth. |
| [`engineering-standards.md`](engineering-standards.md) | 13k | **How** it is built. Read *Deviations from the scaffold* first, then only the § you need. |
| [`adr/`](adr/README.md) | index | You are about to change something and want to know whether the current shape was chosen or inherited. **Never read the folder** — resolve the number. |

## Working agreements

| Document | ~tok | Read it when |
|---|---|---|
| [`AGENT-MEMORY.md`](AGENT-MEMORY.md) | 1k | **Before starting any work.** Cheap; just read it. |
| [`ci-setup.md`](ci-setup.md) | 3k | What each workflow runs, what gates a merge, and how a review verdict is posted and read. |
| [`agents/`](agents/README.md) | index | You are wearing a role hat. Every role contract **never auto-loads** — open them yourself. |
| [`../CONTRIBUTING.md`](../CONTRIBUTING.md) | 3k | Branching, claiming, commits, PRs, and the release procedure. |
| [`../AGENTS.md`](../AGENTS.md) | 2k | Loads automatically. The non-negotiables and the role routing table. |

## Role contracts — `agents/`

Loaded **on demand by role**, not by directory.

| Contract | Open it when |
|---|---|
| [`code-reviewer.md`](agents/code-reviewer.md) | You are reviewing a change — **anywhere** in the repo |
| [`platform.md`](agents/platform.md) | You are touching CI/CD, packaging, or the release path |


Two more load by directory proximity from the subtree they govern: the **Coding** contract at
[`../MarqSpec.Client.Finnhub/AGENTS.md`](../MarqSpec.Client.Finnhub/AGENTS.md) and the **QA** contract at
[`../MarqSpec.Client.Finnhub.IntegrationTests/AGENTS.md`](../MarqSpec.Client.Finnhub.IntegrationTests/AGENTS.md).
[`agents/README.md`](agents/README.md) explains why they split that way.

## What is not here

- **Task specs and acceptance criteria.** They live in the **GitHub issue**. A spec here duplicates the
  tracker and drifts from it.
- **API reference and usage examples.** They live in the [root README](../README.md), the
  [package README](../MarqSpec.Client.Finnhub/README.md) that ships inside the NuGet package, and the runnable
  [samples](../MarqSpec.Client.Finnhub.Samples/README.md).

---
*Adding a document? Add its row here in the same PR — a document nothing routes to is a document nobody opens.*
