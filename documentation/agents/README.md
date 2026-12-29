# Role contracts

The contracts below govern work in this repo. They differ in **how they load**, and that difference is deliberate.

| Contract | Where | Loads |
|---|---|---|
| Coding | [`MarqSpec.Client.Finnhub/AGENTS.md`](../../MarqSpec.Client.Finnhub/AGENTS.md) | the subtree file by **directory proximity**, on your first read of a file in the library |
| QA | [`MarqSpec.Client.Finnhub.IntegrationTests/AGENTS.md`](../../MarqSpec.Client.Finnhub.IntegrationTests/AGENTS.md) | the subtree file by **directory proximity**, on your first read in that project |
| Code Reviewer | [`code-reviewer.md`](code-reviewer.md) | **never automatically — open it yourself** |
| Platform | [`platform.md`](platform.md) | **never automatically — open it yourself** |


## Why the role contracts live here

A contract belongs where it will load when it applies.

The Coding and QA contracts are **subtree**-scoped: the work they govern is identifiable by the files being
edited, so directory proximity delivers them exactly when needed and costs nothing otherwise.

The Reviewer, Platform and other role contracts are **role**-scoped: they follow *what you are doing*, not
where a file sits. Reviewing happens across the whole diff; platform work touches the workflows, packaging
and the release path; orchestrating reads the issues and launches other sessions — artifacts and acts scattered
across the tree. Putting any of them where it would auto-load would load it for everyone who happens to touch
the directory, which is how a contract becomes noise.

**The cost of that design is that they will not arrive on their own.** Wearing one of those hats without opening
its contract is the most common way agents get this repo wrong, which is why the routing table at the top of
[`AGENTS.md`](../../AGENTS.md) says so out loud.

## The `CLAUDE.md` shims

Every `AGENTS.md` has a one-line `CLAUDE.md` beside it holding `@AGENTS.md`. Claude Code reads `CLAUDE.md`;
`AGENTS.md` is the cross-tool standard. **Deleting a shim as redundant silently unloads that contract** — the
files look duplicative and are not.

## Project addenda and subfolder files

A repository specialises the scaffold's rules without editing the scaffold's files, so a template fix can still
reach them. **An addendum only adds rules**; changing a rule the scaffold ships is a fix to the scaffold, not a
local edit.

- **Subfolder files:** the library and the integration tests carry their own `AGENTS.md`, each with a
  `CLAUDE.md` shim beside it. The nearest `AGENTS.md` wins inside its subtree, except for the rules the root
  `AGENTS.md` marks *Never overridable*: the review gate and the maintainer-only merge.
- **A repeated failure gets one line** in the nearest addendum, through a normal PR that cites the issue and the
  reason it keeps happening. A failure that has happened once is not yet a rule.
- **`scripts/check-docs.py` enforces this:** it fails an addendum or subfolder `AGENTS.md` sentence that names a
  *Never overridable* rule with a relaxing word and no negation, and an addendum the
  [documentation index](../README.md) does not link.

## Never mix hats in one pass

If you carry more than one role, run them separately. QA writes tests from the requirement, blind to the
implementation; review reads the implementation against the requirement. Whoever launches both
wears neither. Doing any pair at once collapses the independence that makes either worth running.
