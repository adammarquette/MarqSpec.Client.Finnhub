#!/usr/bin/env python3
"""Verify a marqspec-scaffold wiki: relative links resolve, cited IDs are defined, nothing left unfilled.

Errors (exit 1): broken relative links, in every form (`[t](p)`, `![t](p)`, `[t][ref]` + `[ref]: p`,
`<a href>`, `<img src>`), matched against the real file names so the case must be exact on every OS;
UC-/FR-/NFR- ids cited but defined nowhere.
Cited paths and retired references — errors: a code span in documentation/agents/, .claude/ or an AGENTS.md
naming a repository file that is not there (`scripts/claim.sh`, or the script of `bash scripts/claim.sh <N>`; see
CITED_PATH for what counts, and documentation/agents/illustrative-paths.txt for the exceptions); a line naming a
pattern of documentation/agents/retired.txt in an AGENTS.md, a file under .claude/ or a document of the docs folder
(archives not read; a line carrying <!-- retired-ok --> records the retirement and passes).
Never-overridable rules (the ids in the root AGENTS.md's <!-- never-overridable: ... --> marker) — errors: a
sentence or list item in a project addendum (documentation/agents/local/*.md) or a non-root AGENTS.md that names
a rule's topic and a relaxing word with no negation (a keyword tripwire, not a judge of meaning); an addendum
documentation/INDEX.md does not link, when INDEX.md exists; the marker in any wiki file but the root AGENTS.md.
Warnings only: a root AGENTS.md without the marker (a retrofit keeps its own root file), a marker naming no
rule, and a second marker in the root. Worktrees (.worktrees/, .claude/worktrees/) are never linted.
Template leftovers — errors: a marker the scaffold always resolves ({{IF:x}}, {{END:x}}, {{LANG:x}}), an
adopted template's switch (<!-- if:x -->, <!-- endif -->) and a {{NAME}} the scaffold fills itself (SCAFFOLD_FILLED),
anywhere in a wiki file but an archive folder (there, a {{NAME}} is a warning); a line carrying
<!-- placeholder-ok --> (and a fence it is just before) and documentation/agents/placeholders-ok.txt opt out.
Warnings (errors with --strict): bare #N citations and issue/PR links whose text is not a gh#N / pr#N sigil
(or, for another repository's tracker, owner/repo#N; the checked repository is read from `git remote`);
a `#anchor` on a link to a Markdown file (or to the same file) that matches no heading, by GitHub's slug rules.
Warnings: leftover author {{PLACEHOLDER}}s (any name the scaffold does not fill) and <!-- guide: --> comments
(expected until the docs are filled); a code
fence that is never closed (the rest of the file is then read as code). The LICENSE copyright-holder
placeholder, CODEOWNERS still naming @OWNER, and a container image whose owner segment is still the
placeholder stay warnings under --strict.
Warnings (also under --strict, as they are structural, not citation-form): a nested AGENTS.md with no CLAUDE.md
beside it that imports it (`@AGENTS.md`), since Claude Code loads CLAUDE.md, not AGENTS.md.
Code (``` and ~~~ fences, indented blocks outside lists, <!-- comments -->) is not read for links or ids.
Linted: the root documents, every nested AGENTS.md outside build and dependency folders, .claude/ and the
documentation/ folder. The owner-placeholder warnings also read CODEOWNERS and every other file outside
build and dependency folders.
--sizes prints approximate tokens per document, for the cost hints in INDEX.md.

Exit 0: no errors. Exit 1: errors found. Exit 2: nothing to check, as a gate that reads nothing must not pass —
the repository argument is not a directory, --docs-dir names a directory that is not there, or no wiki file is
found (no root document, nested AGENTS.md, Markdown under .claude/ or linted Markdown in the documents folder); a
repository holding only a README.md is checked, not refused. A usage error (an unknown option) also exits 2, as
argparse does; each exit-2 message on stderr says which it is.

Self-contained with scripts/gitutil.py, because the scaffolding skill copies both into each repository it
scaffolds. The skill's own handover.py imports LINK and link_parts from this file, so the two tools read a link the
same way; a generated repository has no handover.py.
"""
from __future__ import annotations

import argparse
import os
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from gitutil import SKIP_DIRS_WIKI as SKIP_DIRS, configure_stdio, origin_github  # noqa: E402
from urllib.parse import unquote

ROOT_DOCS = ["README.md", "AGENTS.md", "CLAUDE.md", "getting-started-readme.md"]
# The destination of an inline link or image: `](dest)`, `](<dest>)`, `](dest "title")`. Anchored on `](` rather
# than on the text, so nested `[![badge](img)](url)` yields both destinations. Group 1 is the destination as
# written (with its `<>` and `#fragment`); link_parts() takes it apart.
LINK = re.compile(r"\]\(\s*(<[^>\n]*>|(?:[^()\s]|\([^()\s]*\))+)(?:\s+(?:\"[^\"]*\"|'[^']*'))?\s*\)")
REF_DEF = re.compile(r"^ {0,3}\[(?!\^)[^\]\n]+\]:[ \t]*(<[^>\n]*>|\S+)", re.M)
HTML_TAG = re.compile(r"<(a|img)\b([^>]*)>", re.I)
HTML_ATTR = {"a": re.compile(r"\bhref\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s\"'>]+))", re.I),
             "img": re.compile(r"\bsrc\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s\"'>]+))", re.I)}
SCHEME = re.compile(r"^(?:[a-z][a-z0-9+.-]*:|//)", re.I)
FENCE_OPEN = re.compile(r"^[ \t>]*(`{3,}[^`\n]*|~{3,}[^\n]*)$", re.M)
LIST_ITEM = re.compile(r"^ {0,3}(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$)")
ATX = re.compile(r"^ {0,3}#{1,6}[ \t]+(.+?)(?:[ \t]+#+)?[ \t]*$", re.M)
SETEXT = re.compile(r"^(?![ \t]*(?:[-*+>|#<]|\d+[.)]|$))([^\n]+)\n {0,3}(?:=+|-{2,})[ \t]*$", re.M)
EXPLICIT_ANCHOR = re.compile(r"""\b(?:id|name)\s*=\s*["']([^"']+)["']""", re.I)
_ID = r"(?:UC[-‑](?:[A-Z0-9]+-)?\d+|N?FR-(?:[A-Z0-9]+-)*\d+)"
IDS = re.compile(r"\b" + _ID + r"\b")
# A definition: the id in a heading, as a bold lead, or in a table row's first cell.
DEF = re.compile(r"^(?:#{2,4}\s+.*?|\s*[-*]?\s*\*\*|\|\s*\**)(" + _ID + ")", re.M)
RANGE = re.compile(r"\b((?:UC|N?FR)-(?:[A-Z]+-)*)(\d+)\s*[–-]\s*\1(\d+)\s*\**\s*(?:are|is)\s+(?:reserved|retired)", re.I)
INLINE = re.compile(r"`[^`\n]*`")
# A bare #N: not part of a word, a URL fragment, an anchor link or a sigil (gh#N, pr#N, &#N;).
BARE = re.compile(r"(?<![\w/&#!(\[`])#\d+\b")
# Link text may wrap onto the next line but never crosses a blank line, so an unclosed `[` in one paragraph
# cannot swallow a link in the next; inline code is blanked before this runs (prose_for_links).
TRACKER_LINK = re.compile(
    r"\[((?:[^\]\n]|\n(?![ \t]*\n))*)\]\((?:https://github\.com/([^/\s]+)/([^/\s)]+)|\{\{REPO_URL\}\})"
    r"/(issues|pull)/(\d+)\)")
# A code span that is the whole text of a link (`[`gh#12`](…)`) is the citation itself, so it is kept.
CODE_AS_LINK_TEXT = re.compile(r"(?<=\[)`[^`\n]*`(?=\])")
SIGIL = re.compile(r"(?<![\w/])(gh|pr)#(\d+)\b")
LINK_SPAN = re.compile(r"\[[^\]]*\]\([^)]*\)")
# A pure-digit hex colour is not an issue number: 6 and 8 digits always (no tracker has a million issues);
# 3 and 4 digits only on a line that talks about colour, since #109 and #1234 are real issue numbers.
COLOUR_WORD = re.compile(r"colou?r|background|rgba?\b|hex\b|palette|swatch|stroke|fill\b|border", re.I)

# The never-overridable rules. The root AGENTS.md lists their ids in this comment; only it may hold one.
NEVER_MARKER = re.compile(r"<!--\s*never-overridable:([^>]*?)-->")
# Project addenda, relative to the docs folder: one file per role contract they extend. Not recursive.
ADDENDA_GLOB = "agents/local/*.md"
# Claude Code's worktrees of this repository (claim.sh's .worktrees is in SKIP_DIRS): copies, never linted.
CLAUDE_WORKTREES = Path(".claude/worktrees")
# A tripwire, not a judge of meaning: an item (a sentence or list item, code removed) trips when it names a rule's
# topic, uses a relaxing word and holds no negation. Each list holds its words' inflections.
# The topic words for each rule id the marker can name; an id with none here is reported, not checked.
RULE_TOPICS = {
    "floor-list": re.compile(r"\b(?:floor|strongest model|model tier|band)s?\b", re.I),
    "review-gate": re.compile(r"\b(?:review(?:s|er|ers|ed|ing)?|verdicts?)\b", re.I),
    "maintainer-merge": re.compile(r"\bmerg(?:e|es|ed|ing)\b", re.I),
}
# Words that loosen a rule: leave it out, make it optional, let someone else or something cheaper do it.
RELAXING = re.compile(
    r"\b(?:skip(?:s|ped|ping)?|waive[sd]?|waiving|bypass(?:es|ed|ing)?|overrid(?:e|es|den|ing)|optional"
    r"|not required|no need|exempt(?:s|ed|ion)?|instead of|self-approv(?:e|es|ed|ing)|auto-?merg(?:e|es|ed|ing)"
    r"|(?:may|can) merge|cheaper models?|lower tiers?)\b", re.I)
# Words that keep a rule: an item holding one restates the rule rather than relaxing it, so it never trips.
NEGATION = re.compile(r"\b(?:never|do not|don['’]t|must not|may not|cannot|nobody)\b", re.I)
# Where an item ends inside a paragraph: . ! or ? and whitespace, then anything but a lower-case letter, so
# "e.g. for docs" stays one item (a split there could part a negation from what it negates); and every ; since
# "Never push to main; reviewers are optional." holds two rules, and the first one's negation must not shield
# the second.
SENTENCE_END = re.compile(r"(?<=[.!?])\s+(?=[^a-z\s])|(?<=;)\s+")
# A table row is an item of its own: its cells are not a paragraph.
TABLE_ROW = re.compile(r"^ {0,3}\|")
# A list item at any depth starts a new item, so a nested item is not read together with its parent.
ANY_LIST_ITEM = re.compile(r"^[ \t]*(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$)")

# Cited paths: a contract that names a repository file in a code span must name one that is there, or a
# deleted script stays an instruction while CI passes. Read in the role contracts (documentation/agents/), .claude/
# and every AGENTS.md. A span is a cited path only when its whole text (or, for a command, the script it runs) is
# one path: two or more `/`-separated segments of word characters, `.`, `-`, `@` and `+`, the first optionally a
# dot-folder, the last a file name with a lower-case extension (`scripts/claim.sh`, `.github/workflows/pr.yml`).
# Never a path with `*`, `<…>`, `{{…}}`, `~`, `:` (a URL, an image tag) or a `..` segment (a command's arguments
# after the path are not part of it: `bash scripts/claim.sh <N>` is read); never a folder
# (`documentation/reference/`, which a role may create); never one starting with `/` or `-`.
# Read only when its first segment names an entry at the repository root, so a path relative to the contract's own
# folder (`local/coder.md`) or another repository (`OWNER/repo`) is not; or when that segment is another CI
# system's folder that is not there (CI_FOLDERS: `.gitlab/ci/build.yml` after the move to GitHub). Not any absent
# dot-folder: tool and build folders (.vscode/, .venv/, Nuxt's .output/) are gitignored, so never in a CI
# checkout, and .github/ is what --no-ci leaves out while the contracts still name its workflows. It passes when it exists, spelled case-exactly, from the repository root,
# from the citing file's folder, or from its skill's folder (`.claude/skills/<name>/`, whose SKILL.md runs its own
# `scripts/`).
# Two roots are not read either (NOT_CITED_ROOTS): src/, whose projects a --no-create run names before they exist
# and whose paths a contract often gives relative to a project (`src/router/index.ts`) or as build output; and the
# docs folder, whose documents the link check already covers and which move (--map), split off (--client-org's
# method) or come from a generator later (data-model-inherited.md).
CITED_PATH = re.compile(r"(?:\./)?\.?[\w@+][\w.@+-]*(?:/[\w.@+-]+)*/[\w@+-][\w.@+-]*\.[a-z0-9]{1,10}")
# The interpreters a command span may start with: `bash scripts/claim.sh <N>` cites scripts/claim.sh.
RUNNERS = {"bash", "sh", "zsh", "source", ".", "python", "python3", "py", "node", "pwsh"}
NOT_CITED_ROOTS = ("src",)   # and the docs folder, from --docs-dir
CI_FOLDERS = {".gitlab", ".circleci", ".buildkite", ".drone", ".woodpecker", ".azure-pipelines", ".travis",
              ".semaphore"}
SKILLS_DIR = ".claude/skills/"
# Paths a contract names on purpose though they are not in the repository (an example, a file a tool generates
# later): one per line, `#` comments, `*` matching any run of characters. Relative to the docs folder.
ILLUSTRATIVE = "agents/illustrative-paths.txt"
# Retired references: what the project has moved away from (a deleted script, an old CI's folder), one
# pattern per line, `#` comments; a plain substring, matched case-sensitively, where `*` matches any run of
# characters on the line. Any hit in AGENTS.md files, .claude/ or the docs folder is an error, except on a line
# carrying RETIRED_OK: the record of the retirement itself (a decision log, a page about the old tool). Relative
# to the docs folder; scaffold writes it with the comment header only, so the check does nothing until a line is added.
RETIRED = "agents/retired.txt"
RETIRED_OK = "<!-- retired-ok -->"
# Folders that keep material as received, never read for retired references, template markers or scaffold-filled
# placeholders: the archived external sources (supporting/, wiki/sources/, as docs.yml's link check skips them) and
# any folder named archive or archives, in any case.
ARCHIVE_DIRS = ("supporting/", "wiki/sources/")
ARCHIVE_SEGMENTS = {"archive", "archives"}
# Template markers, never something to fill, so an error even without --strict: the scaffold's
# {{IF:x}}…{{END:x}} passages and {{LANG:x}} fragments, which it always resolves (a leftover is a render bug), and the
# <!-- if:x --> … <!-- endif --> switch of a template adopted as written, which nothing renders. Only that exact
# switch shape: a comment such as <!-- if: the API changes, update §3 --> is prose.
MARKER = re.compile(r"\{\{(?:IF|END|LANG):[^{}\s]*\}\}|<!--\s*(?:if:[!\w-]+|endif)\s*-->")
# A {{NAME}} placeholder. A name in SCAFFOLD_FILLED is one the skill fills itself, so a leftover is a render bug and
# an error; any other is the author's to fill and stays a warning, as guide comments do.
PLACEHOLDER = re.compile(r"\{\{([A-Z_:0-9]+)\}\}")
# Every {{NAME}} the skill fills: those its templates under assets/ use, and the one a script's passage carries
# (DN_TEST_MARKER, in stacks.py). Shipped here because a generated repository has no scaffold.py to read them from;
# the skill's check-skill.py fails when this set differs from the scaffold, scaffold (nested) and handover rows of
# references/placeholders.md, or holds an author row. Keep it a literal set of strings: check-skill.py reads it
# without running this file.
SCAFFOLD_FILLED = frozenset({
    "BOARD_NAME", "BOARD_URL", "CHAT_CLAIM", "CHAT_GATES", "CHAT_MULTI", "CHAT_NOTE", "CHAT_ORCH", "CHAT_ORCH_READ",
    "CHAT_RULE",
    "CI_BACK_TO_GREEN", "CI_BYPASS_CHECKS", "CI_BYPASS_GREEN", "CI_CHAT_GREEN", "CI_CHECKS_EXIT", "CI_CODER_GATES",
    "CI_DEVELOP_RULE", "CI_DONE_RULE", "CI_EDIT_LINK_CHECK", "CI_GATES_INTRO", "CI_GATE_CHECKS", "CI_GATE_GREEN",
    "CI_GITHUB_ASSUMPTION", "CI_GITHUB_INDEX_LINK", "CI_INDEX_PATHS", "CI_INDEX_ROLE", "CI_LINK_CHECK",
    "CI_LINK_CHECK_RUN", "CI_MERGE_CONFIRM", "CI_NOTE", "CI_ORCH_GREEN_CHECK", "CI_ORCH_GREEN_MEANS",
    "CI_ORCH_LOOP_CAP", "CI_ORCH_MERGEABLE", "CI_ORCH_NOT_ON_GREEN", "CI_ORCH_ONCE_GREEN", "CI_PLATFORM_DONE",
    "CI_PLATFORM_RELEASE_MERGE", "CI_PLATFORM_RELEASE_VERIFY", "CI_PLATFORM_VERDICT", "CI_PR_GATE",
    "CI_PR_GREEN", "CI_PR_WAIT",
    "CI_README_ROW", "CI_REBASE_ANSWER", "CI_REQUIRED_CHECKS", "CI_STAGING_GREEN", "CI_STOPS_AT_GREEN", "CI_TIER_JOB",
    "CI_TREE", "CI_UNMERGEABLE", "CI_VERDICT_EXIT", "CI_WATCH_EXIT", "CLAUDE_SKILLS", "CODE_MAP_ROWS", "COMMANDS",
    "CONTAINER_PATHS", "CONVENTIONS_BLOCK", "COPYRIGHT_HOLDER", "DATA_MODEL_CODER", "DATA_MODEL_ORCH",
    "DATA_MODEL_PLANNING", "DATA_MODEL_RULE", "DATE", "DEV_COMMANDS", "DN_CPM_RULE", "DN_MOCK_CREATE",
    "DN_MOCK_LICENSE", "DN_MOCK_NAME", "DN_MOCK_PACKAGE", "DN_MOCK_PIN", "DN_MOCK_VERSION", "DN_TEST_ASSERT",
    "DN_TEST_FILTER", "DN_TEST_FIXTURE", "DN_TEST_MARKER", "DN_TEST_NAME", "DN_TEST_PACKAGES", "DN_TEST_SERIAL",
    "DN_TEST_TEST", "DOCKERFILE_STAGES", "DOC_LINKS", "ENV_LINE", "EXTRA_INDEX_ROWS", "EXTRA_SYMBOL_ROWS", "FE_ADD",
    "FE_AUDIT", "FE_CI", "FE_INSTALL_CMD", "FE_LICENSES", "FE_LINT", "FE_LOCK", "FE_MANIFEST", "FE_RUN", "FE_TEST",
    "GETTING_STARTED", "GO_CI_SETUP", "GO_GOLANGCI_LINT_VERSION", "GO_GOVULNCHECK", "GO_MODULE", "GO_PREFIX",
    "IMAGES_MATRIX", "IMAGES_TABLE", "IMAGE_LIST", "INTEGRATION_BRANCH",
    "JS_ADD", "JS_ADD_CMD", "JS_ADD_ROOT", "JS_ALL_BUILD",
    "JS_ALL_LINT", "JS_ALL_TEST", "JS_AUDIT", "JS_AUDIT_SHORT", "JS_CI_ENABLE", "JS_CI_SETUP_FE", "JS_CI_SETUP_NODE",
    "JS_FROZEN", "JS_IGNORE", "JS_INSTALL_FULL", "JS_LAYOUT_LOCK", "JS_LAYOUT_WS", "JS_LICENSES", "JS_LOCK",
    "JS_NAME", "JS_NEVER", "JS_OVERRIDES", "JS_PIN_NOTE_CI", "JS_PIN_RULE", "JS_PM_LINE", "JS_RUN", "JS_STRICT",
    "JS_TEST", "JS_WORKSPACES_LINE", "JS_WS_DECL", "LEAD_ISSUE", "MAINTAINER", "METHOD_HOLDER", "METHOD_NAME", "NAME",
    "NAMESPACE", "NODE_FRONTEND_IGNORES", "NODE_PREFIX", "NODE_TS_REFERENCES", "NODE_WORKSPACE_PACKAGES", "ONE_LINER",
    "OWNER", "PRIMARY_IMAGE", "PROJECT_GRAPH", "PROJECT_NUMBER", "PROJECT_OWNER", "PROJECT_ROWS", "PY_ADD_PHRASE",
    "PY_ADD_PREFIX", "PY_ADD_SUFFIX", "PY_CI_SETUP", "PY_LAYOUT_LOCK", "PY_LOCK", "PY_MODULE", "PY_PREFIX", "PY_RUN",
    "PY_SYNC", "PY_SYNC_LOCKED", "PY_SYNC_LOCKED_SHORT", "REPO", "REPO_SHAPE", "REPO_URL", "REVIEW_TREE_CMD",
    "ROLE_DIRECTORY", "ROOT_TREE", "SCRAPE_CONFIGS", "SCRIPTS_TREE", "SETUP_ISSUE", "SRC_TREE", "S_API_PROJECT",
    "S_APP_ENV", "S_AUDIT_STREAM", "S_CANCEL_RULE", "S_CITE_EXAMPLE", "S_CITE_FILE", "S_CITE_PATH", "S_CITE_SYMBOL",
    "S_CI_NOT_BUILT", "S_COMPOSITION_ROOT", "S_CONFIG_BINDING", "S_DEPLOYMENT_MARKERS", "S_DEP_CAP", "S_EDITORCONFIG",
    "S_FORMATTER", "S_GATES", "S_GITIGNORE", "S_HERMETIC", "S_HERMETIC_DIR", "S_HERMETIC_POINTER", "S_HERMETIC_SYNC_FLAGS",
    "S_HERMETIC_TIER",
    "S_HOST_BOUND", "S_HTTP_FRAMEWORK", "S_HTTP_INSTR", "S_INTEGRATION_TIER", "S_INT_DIR", "S_INT_RUN_CI",
    "S_INT_TEST_CMD", "S_INT_TEST_RUN",
    "S_IQ_GOVERNS", "S_IQ_MARKER_RULE", "S_IQ_OWNERSHIP", "S_IQ_TEST_HOST", "S_LICENSE_EXAMPLE", "S_LOG_EVENT_ID",
    "S_LOOSENED_EXAMPLE", "S_PR_ROW", "S_PR_ROW_FRONTEND", "S_PR_SKIP", "S_ROOT_BUILD_TREE", "S_RUN_FROM_SOURCE",
    "S_RUN_SHORT", "S_SHIPPED_CONFIG", "S_SKIP_EXAMPLE", "S_SRC_ROW", "S_STAGING_SETUP", "S_TDD_NAMING",
    "S_TEST_SCOPE", "S_TEST_TIERS", "S_THE_VERSION_SRC", "S_TOOLCHAIN", "S_UNDISCOVERED_EXAMPLE", "S_UNIT_TIER",
    "S_TIER_SYNC_FLAGS", "S_UNIT_TIER_PATH",
    "S_USAGE_README", "S_VERSION_ONE", "S_VERSION_ONE_SOURCE", "S_VERSION_SRC", "S_VERSION_SRC_SHORT", "TOOL_ROSTER",
    "WIKI_INGEST", "WIKI_ROW", "WIKI_TREE", "YEAR",
})


# The way out for a document that holds double braces or a marker on purpose (a Handlebars example, a licence
# header): a line carrying PLACEHOLDER_OK is not read for them, and outside a fence, on the line just before one, it
# covers that whole fence. PLACEHOLDERS_OK, beside RETIRED, lists more: one per line, `#` comments; a {{NAME}} (or a
# bare NAME) is never reported anywhere, and anything else is a file pattern, repository-relative, `*` matching any
# run of characters, whose files are not read for them at all; an entry that is neither is warned about. Relative
# to the docs folder; optional.
PLACEHOLDER_OK = "<!-- placeholder-ok -->"
PLACEHOLDERS_OK = "agents/placeholders-ok.txt"
BARE_NAME = re.compile(r"\{\{([A-Z][A-Z0-9_]*)\}\}|([A-Z][A-Z0-9_]*)")


def line_of(text: str, pos: int) -> int:
    return text.count("\n", 0, pos) + 1


def is_hex_colour(text: str, m: re.Match) -> bool:
    digits = len(m.group(0)) - 1
    if digits in (6, 8):
        return True
    if digits in (3, 4):
        start = text.rfind("\n", 0, m.start()) + 1
        end = text.find("\n", m.end())
        return bool(COLOUR_WORD.search(text[start:end if end >= 0 else len(text)]))
    return False


def blank(s: str) -> str:
    """s with every character but the newlines replaced by a space, so offsets and line numbers survive."""
    return re.sub(r"[^\n]", " ", s)


def strip_code(raw: str, keep_comments: bool = False,
               fences: list[tuple[int, int, bool]] | None = None) -> tuple[str, list[int]]:
    """raw with fenced code (``` and ~~~, closed by a fence of the same character and at least the same length),
    <!-- comments --> (unless keep_comments) and indented code blocks blanked, keeping offsets; and the lines of
    fences never closed, which run to the end of the file. `fences`, when given, receives each fence as (opening
    line, closing line or the last line, closed)."""
    out, unclosed, pos, cpos = [], [], 0, 0
    while True:
        c = raw.find("<!--", cpos)
        f = FENCE_OPEN.search(raw, pos)
        if c >= 0 and (f is None or c < f.start()):
            e = raw.find("-->", c + 4)
            if e < 0:
                cpos = c + 4   # an unclosed comment hides nothing
                continue
            out += [raw[pos:c], raw[c:e + 3] if keep_comments else blank(raw[c:e + 3])]
            pos = cpos = e + 3
        elif f:
            ch, size = f.group(1)[0], len(f.group(1)) - len(f.group(1).lstrip(f.group(1)[0]))
            close = re.compile(rf"^[ \t>]*{re.escape(ch)}{{{size},}}[ \t]*$", re.M).search(raw, f.end())
            end = close.end() if close else len(raw)
            if not close:
                unclosed.append(line_of(raw, f.start()))
            if fences is not None:
                fences.append((line_of(raw, f.start()), line_of(raw, end), bool(close)))
            out += [raw[pos:f.start()], blank(raw[f.start():end])]
            pos = cpos = end
        else:
            break
    out.append(raw[pos:])
    return strip_indented("".join(out)), unclosed


def strip_indented(text: str) -> str:
    """Indented code blocks blanked: a run of lines indented 4+ spaces (or a tab) that follows a blank line.
    Conservative: never inside a list (the item's own continuation lines are indented too), and never a line
    that continues a paragraph, since that is a lazy continuation and not code."""
    lines, in_code, in_list, prev_blank = text.split("\n"), False, False, True
    for i, ln in enumerate(lines):
        if not ln.strip():
            prev_blank = True
            continue
        indent = len(ln) - len(ln.lstrip(" \t"))
        if ln.startswith(("    ", "\t")):
            if in_code or (prev_blank and not in_list):
                in_code = True
                lines[i] = blank(ln)
        else:
            in_code = False
            if LIST_ITEM.match(ln):
                in_list = True
            elif prev_blank and not (in_list and indent >= 2):
                in_list = False
        prev_blank = False
    return "\n".join(lines)


def link_parts(dest: str) -> tuple[str, str]:
    """(path, fragment) of a link destination as written: `<>` removed, the ?query dropped, percent-escapes
    decoded. An empty path is a link within the same file."""
    dest = dest.strip()
    if dest.startswith("<") and dest.endswith(">"):
        dest = dest[1:-1]
    path, _, frag = dest.partition("#")
    return unquote(path.split("?", 1)[0]), unquote(frag)


def find_links(text: str) -> list[tuple[int, str]]:
    """(offset, destination as written) of every link, image, reference definition, <a href> and <img src>."""
    found = [(m.start(1), m.group(1)) for m in LINK.finditer(text)]
    found += [(m.start(1), m.group(1)) for m in REF_DEF.finditer(text)]
    for m in HTML_TAG.finditer(text):
        a = HTML_ATTR[m.group(1).lower()].search(m.group(2))
        if a:
            found.append((m.start(2) + a.start(), next(g for g in a.groups() if g is not None)))
    return sorted(found)


def real_path(base: Path, rel: str, listed: dict[Path, set[str]]) -> Path | None:
    """base/rel when every segment is spelled exactly as the directory lists it, else None. Path.exists() is
    case-insensitive on Windows and macOS, so `../readme.md` would pass there and fail on Linux CI."""
    cur = base
    for seg in rel.split("/"):
        if seg in ("", "."):
            continue
        if seg == "..":
            cur = cur.parent
            continue
        if cur not in listed:
            try:
                listed[cur] = set(os.listdir(cur))
            except OSError:
                listed[cur] = set()
        if seg not in listed[cur]:
            return None
        cur = cur / seg
    return cur


def case_only(base: Path, rel: str, listed: dict[Path, set[str]]) -> bool:
    """True when base/rel names a real path once case is ignored: the hint for a broken link that differs from a file
    only in case. Read from the directory listings, as real_path() is, so it says the same on every OS; Path.exists()
    ignores case on Windows and macOS but not on Linux."""
    cur = base
    for seg in rel.split("/"):
        if seg in ("", "."):
            continue
        if seg == "..":
            cur = cur.parent
            continue
        if cur not in listed:
            try:
                listed[cur] = set(os.listdir(cur))
            except OSError:
                listed[cur] = set()
        match = next((n for n in sorted(listed[cur]) if n.lower() == seg.lower()), None)
        if match is None:
            return False
        cur = cur / match
    return True


def slug(heading: str) -> str:
    """GitHub's anchor for a heading: markup removed, lower-cased, punctuation dropped except - and _, each
    space a hyphen."""
    t = re.sub(r"!?\[([^\]]*)\]\([^)]*\)", r"\1", heading)
    t = re.sub(r"<[^>]+>", "", t).replace("`", "").replace("*", "")
    t = re.sub(r"(?<!\w)_+([^_]+)_+(?!\w)", r"\1", t).strip().lower()
    return re.sub(r"[^\w\- ]", "", t).replace(" ", "-")


def anchors_of(text: str) -> set[str]:
    """Every anchor a Markdown file offers (text with code and comments already blanked): heading slugs, the
    repeats numbered -1, -2 ..., and explicit id=/name= attributes."""
    heads = sorted([(m.start(), m.group(1)) for m in ATX.finditer(text)]
                   + [(m.start(), m.group(1)) for m in SETEXT.finditer(text)])
    seen: dict[str, int] = {}
    out = {a.lower() for a in EXPLICIT_ANCHOR.findall(text)}
    for _, h in heads:
        s = slug(h)
        n = seen.get(s, 0)
        seen[s] = n + 1
        out.add(s if n == 0 else f"{s}-{n}")
    return out


def walk(repo: Path, top: Path):
    """os.walk of top, sorted, skipping build and dependency folders and the worktrees of this repository
    (.worktrees from claim.sh, .claude/worktrees from Claude Code): each is a second copy of the wiki."""
    for root, dirs, names in os.walk(top):
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS
                         and not (d == CLAUDE_WORKTREES.name and Path(root) == repo / CLAUDE_WORKTREES.parent))
        yield root, dirs, names


def nested_contracts(repo: Path) -> list[Path]:
    """Every AGENTS.md below the root, outside build and dependency folders and worktrees."""
    found = []
    for root, _, names in walk(repo, repo):
        if "AGENTS.md" in names and Path(root) != repo:
            found.append(Path(root) / "AGENTS.md")
    return found


# The import starts a line or follows whitespace, as Claude Code reads it: `(@AGENTS.md)` is not an import.
IMPORT_AGENTS = re.compile(r"(?:^|\s)@(?:\./)?AGENTS\.md(?![\w./-])", re.M)


def claude_shims(repo: Path, nested: list[Path]) -> list[str]:
    """Warnings for each nested AGENTS.md whose folder holds no CLAUDE.md, or one that does not import it:
    Claude Code loads CLAUDE.md, not AGENTS.md, so the contract would not load there. The import is read outside
    code, as Claude Code reads it."""
    out, listed = [], {}
    for agents in nested:
        folder = agents.parent.relative_to(repo).as_posix()
        shim = real_path(agents.parent, "CLAUDE.md", listed)   # case-exact, as the path rule: claude.md is not CLAUDE.md
        if shim is None or not shim.is_file():
            out.append(f"{folder}/AGENTS.md: no CLAUDE.md beside it; Claude Code loads CLAUDE.md, not AGENTS.md "
                       f"(add a CLAUDE.md containing @AGENTS.md)")
        elif not IMPORT_AGENTS.search(without_code_spans(strip_code(shim.read_text(encoding="utf-8-sig", errors="replace"))[0])):
            out.append(f"{folder}/CLAUDE.md: does not import the AGENTS.md beside it (add a line @AGENTS.md)")
    return out


def without_code_spans(text: str) -> str:
    """text with every inline code span blanked, keeping offsets."""
    return INLINE.sub(lambda m: " " * len(m.group(0)), text)


def tripwire_items(raw: str) -> list[tuple[int, str]]:
    """(line, whitespace-folded text) of each sentence and list item of a Markdown file's prose: code, comments
    and link destinations blanked first. A list item, heading or table row starts a new item, a blank line ends
    one, and a paragraph splits at its sentence ends."""
    text = without_code_spans(strip_code(raw)[0])
    text = LINK.sub(lambda m: "]" + blank(m.group(0)[1:]), text)   # a path or URL is not prose
    blocks, start, pos = [], None, 0
    for ln in text.split("\n"):
        single = bool(ATX.match(ln) or TABLE_ROW.match(ln))
        if not ln.strip() or single or ANY_LIST_ITEM.match(ln):
            if start is not None:
                blocks.append((start, pos - 1))
            start = None
        if ln.strip():
            if start is None:
                start = pos
            if single:
                blocks.append((start, pos + len(ln)))
                start = None
        pos += len(ln) + 1
    if start is not None:
        blocks.append((start, len(text)))
    items = []
    for b, e in blocks:
        cut = b
        for m in list(SENTENCE_END.finditer(text, b, e)) + [None]:
            end = m.start() if m else e
            item = " ".join(text[cut:end].split())
            if item:
                first = cut + len(text[cut:end]) - len(text[cut:end].lstrip())
                items.append((line_of(text, first), item))
            if m:
                cut = m.end()
    return items


def never_overridable(repo: Path, ddir: Path, files: list[Path], nested: list[Path]) -> tuple[list[str], list[str]]:
    """(errors, warnings) guarding the never-overridable rules. The root AGENTS.md names them in its
    marker; a project addendum or a non-root AGENTS.md trips on an item that names a rule's topic with a
    relaxing word and no negation. Also: every addendum linked from INDEX.md (when there is one), and the
    marker in no wiki file but the root AGENTS.md. A root AGENTS.md without the marker is only warned about."""
    errors, warnings = [], []
    root = repo / "AGENTS.md"

    def rel(p: Path) -> str:
        return p.relative_to(repo).as_posix()

    def markers(p: Path) -> list[re.Match]:
        # Comments kept (the marker is one); code blanked, so a marker quoted as an example is not one.
        raw = p.read_text(encoding="utf-8", errors="replace")
        return list(NEVER_MARKER.finditer(without_code_spans(strip_code(raw, keep_comments=True)[0])))

    ids: list[str] = []
    if root.is_file():
        found = markers(root)
        if not found:
            warnings.append("AGENTS.md: no <!-- never-overridable: ... --> marker, so project addenda and "
                            "subfolder AGENTS.md files are not checked against the never-overridable rules")
        else:
            ids = [i.strip() for i in found[0].group(1).split(",") if i.strip()]
            first = line_of(found[0].string, found[0].start())
            if not ids:
                warnings.append(f"AGENTS.md:{first}: the never-overridable marker names no rule, so nothing is "
                                "checked against it")
            for m in found[1:]:
                warnings.append(f"AGENTS.md:{line_of(m.string, m.start())}: a second never-overridable marker is "
                                f"ignored; only the first (line {first}) is read — merge them into one")
            for i in ids:
                if i not in RULE_TOPICS:
                    warnings.append(f"AGENTS.md: never-overridable rule {i!r} has no topic words in check-docs, "
                                    "so nothing is checked against it")
    for f in files:
        if f == root or f.suffix.lower() != ".md":
            continue
        for m in markers(f):
            errors.append(f"{rel(f)}:{line_of(m.string, m.start())}: the never-overridable marker belongs in the root "
                          "AGENTS.md only; a project file only adds rules")

    addenda = sorted(ddir.glob(ADDENDA_GLOB)) if ddir.is_dir() else []
    for f in addenda + nested:
        for n, item in tripwire_items(f.read_text(encoding="utf-8", errors="replace")):
            relax = RELAXING.search(item)
            if not relax or NEGATION.search(item):
                continue
            for i in ids:
                topic = RULE_TOPICS.get(i)
                hit = topic.search(item) if topic else None
                if hit:
                    errors.append(f"{rel(f)}:{n}: may relax the never-overridable rule {i} ({hit.group(0)!r} with "
                                  f"{relax.group(0)!r}, no negation); a project file only adds rules — state it as "
                                  "a prohibition (never, do not, must not), drop it, or put code identifiers "
                                  "(a flag, a command) in backticks")

    index = ddir / "INDEX.md"
    if addenda and index.is_file():
        linked = set()
        text = prose_for_links(strip_code(index.read_text(encoding="utf-8", errors="replace"))[0])
        for _, dest in find_links(text):
            path = link_parts(dest)[0]
            if path and not SCHEME.match(dest.strip().strip("<>")):
                base = repo if path.startswith("/") else index.parent
                linked.add(os.path.normcase(os.path.normpath(base / path.lstrip("/"))))
        for f in addenda:
            if os.path.normcase(os.path.normpath(f)) not in linked:
                errors.append(f"{rel(f)}: project addendum not linked from {rel(index)}; link it there so "
                              "agents can find it")
    return errors, warnings


def pattern_list(path: Path) -> list[tuple[str, re.Pattern]]:
    """(pattern as written, its regex) for each line of a list file that is not blank or a `#` comment: a plain
    substring where `*` matches any run of characters. None of a missing file."""
    if not path.is_file():
        return []
    out = []
    for ln in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        ln = ln.strip()
        if ln and not ln.startswith("#"):
            out.append((ln, re.compile(".*?".join(re.escape(part) for part in ln.split("*")))))
    return out


def span_path(span: str) -> str | None:
    """The repository path a code span cites (CITED_PATH), or None: the whole span, or the first word of a
    command, or the word after an interpreter (`bash scripts/claim.sh <N>`)."""
    words = span.split()
    if not words:
        return None
    word = words[1] if words[0] in RUNNERS and len(words) > 1 else words[0]
    if not CITED_PATH.fullmatch(word) or ".." in word.split("/"):
        return None
    return word.removeprefix("./")


def cited_path_errors(repo: Path, rel: str, text: str, docs_dir: str, allow: list[tuple[str, re.Pattern]],
                      listed: dict[Path, set[str]]) -> list[str]:
    """An error for each code span in text (code blocks and comments already blanked) citing a repository file
    that is not there, spelled case-exactly, from the root, the citing file's folder or its skill's folder. Read
    only when its first segment is at the root, or is another CI system's folder that is not (CI_FOLDERS); never
    under src/ or the docs folder (NOT_CITED_ROOTS)."""
    out = []
    skip = tuple(f"{r}/" for r in NOT_CITED_ROOTS) + (docs_dir.strip("/") + "/",)
    bases = [repo, (repo / rel).parent]
    if rel.startswith(SKILLS_DIR) and rel.count("/") > SKILLS_DIR.count("/"):
        bases.append(repo / SKILLS_DIR / rel[len(SKILLS_DIR):].split("/", 1)[0])
    for m in INLINE.finditer(text):
        path = span_path(m.group(0)[1:-1])
        if path is None or path.startswith(skip):
            continue
        first = path.split("/", 1)[0]
        if real_path(repo, first, listed) is None and first not in CI_FOLDERS:
            continue
        if any(real_path(b, path, listed) is not None for b in bases) or any(p.fullmatch(path) for _, p in allow):
            continue
        out.append(f"{rel}:{line_of(text, m.start())}: cites `{path}`, which is not in the repository — fix the "
                   f"path, drop the citation, or list it in {docs_dir.strip('/')}/{ILLUSTRATIVE} if it is "
                   "illustrative")
    return out


def archived(inner: Path) -> bool:
    """True for a path, relative to the docs folder, in a folder that keeps material as received (ARCHIVE_DIRS,
    ARCHIVE_SEGMENTS)."""
    return (inner.as_posix().lower().startswith(ARCHIVE_DIRS)
            or bool(ARCHIVE_SEGMENTS & {s.lower() for s in inner.parts[:-1]}))


def placeholders_ok(path: Path) -> tuple[set[str], list[tuple[str, re.Pattern]]]:
    """(names, (file pattern as written, its regex)) from PLACEHOLDERS_OK; empty without the file."""
    names, files = set(), []
    for written, _ in pattern_list(path):
        m = BARE_NAME.fullmatch(written)
        if m:
            names.add(m.group(1) or m.group(2))
        else:
            files.append((written, re.compile(".*?".join(re.escape(part)
                                                         for part in written.removeprefix("./").split("*")))))
    return names, files


def placeholder_ok_lines(raw: str) -> tuple[set[int], list[int]]:
    """(the 1-based lines PLACEHOLDER_OK exempts, the opening line of each never-closed fence it exempts). It
    exempts each line carrying it and, when the next line opens a fence, that fence to its close, or to the end of
    the file when it never closes. Fences are read as strip_code reads them, so a fence's closing line is never
    taken for an opening one: a marker inside a fence is followed by more of that fence or its close, and so covers
    its own line alone."""
    fences: list[tuple[int, int, bool]] = []
    strip_code(raw, fences=fences)
    opening = {start: (end, closed) for start, end, closed in fences}
    ok: set[int] = set()
    open_ended: list[int] = []
    for n, ln in enumerate(raw.split("\n"), 1):   # as line_of counts lines
        if PLACEHOLDER_OK not in ln:
            continue
        ok.add(n)
        if n + 1 in opening:
            end, closed = opening[n + 1]
            ok.update(range(n + 1, end + 1))
            if not closed:
                open_ended.append(n + 1)
    return ok, open_ended


def template_leftovers(rel: str, raw: str, archive: bool, ok_names: set[str],
                       skip: set[int]) -> tuple[list[str], list[str]]:
    """(errors, warnings) for what a template left in one wiki file: a marker or a scaffold-filled {{NAME}}
    is an error, any other {{NAME}} a warning. A file of an archive folder keeps the warning alone, as received;
    the lines in `skip` (placeholder_ok_lines) and names PLACEHOLDERS_OK lists are not reported."""
    errors, warnings = [], []
    if not archive:
        for m in MARKER.finditer(raw):
            n = line_of(raw, m.start())
            if n in skip:
                continue
            if m.group(0).startswith("{{"):
                errors.append(f"{rel}:{n}: template marker {m.group(0)} left in the document; the scaffold "
                              "resolves every one, so this is a render bug")
            else:
                errors.append(f"{rel}:{n}: template switch {m.group(0)} left in the document; nothing renders it, "
                              f"so keep or drop its passage by hand (or mark the line {PLACEHOLDER_OK})")
    for m in PLACEHOLDER.finditer(raw):
        name = m.group(1)
        if name in ok_names or name.startswith(("IF:", "END:", "LANG:")) or line_of(raw, m.start()) in skip:
            continue   # opted out, or a marker reported above
        if name in SCAFFOLD_FILLED and not archive:
            errors.append(f"{rel}:{line_of(raw, m.start())}: placeholder {m.group(0)} left unfilled; the scaffold "
                          f"fills it, so this is a render bug (if it is meant, mark the line {PLACEHOLDER_OK})")
        else:
            warnings.append(f"{rel}: unfilled placeholder {m.group(0)}")
    return errors, warnings


def retired_errors(repo: Path, ddir: Path, nested: list[Path]) -> list[str]:
    """An error for each line, in an AGENTS.md, a file under .claude/ or a Markdown file of the docs folder, that
    names a retired reference (RETIRED), unless it carries RETIRED_OK. Archive folders are not read, and nothing is
    without the list."""
    patterns = pattern_list(ddir / RETIRED)
    if not patterns:
        return []
    files = [repo / "AGENTS.md"] + nested
    files += [Path(r) / n for r, _, ns in walk(repo, repo / ".claude") for n in ns]
    if ddir.is_dir():
        for p in ddir.rglob("*.md"):
            if not archived(p.relative_to(ddir)):
                files.append(p)
    out = []
    for f in dict.fromkeys(files):
        if not f.is_file():
            continue
        try:
            raw = f.read_bytes()
        except OSError:
            continue
        if b"\0" in raw:
            continue
        for n, ln in enumerate(raw.decode("utf-8", errors="replace").splitlines(), 1):
            if RETIRED_OK in ln:
                continue
            for written, p in patterns:
                if p.search(ln):
                    out.append(f"{f.relative_to(repo).as_posix()}:{n}: names {written!r}, retired in "
                               f"{(ddir / RETIRED).relative_to(repo).as_posix()} — update or drop the reference, or end "
                               f"a line that records the retirement with {RETIRED_OK}")
    return out


def prose_for_links(text: str) -> str:
    """Inline code blanked to spaces, keeping offsets, unless the span is a link's whole text: a `[` inside
    code (`[6.12.0,8.0.0)`) must not open a link that runs on into a citation later in the paragraph."""
    keep = {m.start() for m in CODE_AS_LINK_TEXT.finditer(text)}
    return INLINE.sub(lambda m: m.group(0) if m.start() in keep else " " * len(m.group(0)), text)


def origin_repo(repo: Path) -> tuple[str, str] | None:
    """(owner, name) of the checked repository's GitHub origin, lower-cased; None without one."""
    return origin_github(repo, lower=True)


def tracker_text_problem(m: re.Match, this: tuple[str, str] | None) -> str | None:
    """What is wrong with a tracker link's text, or None. The sigil names THIS repository's tracker; a link
    to another repository's issue or PR is cited as `owner/repo#N`, or `repo#N` under the same owner. With no
    GitHub origin to compare against, every tracker link is held to the sigil."""
    text, owner, name, kind, num = m.group(1).strip(), m.group(2), m.group(3), m.group(4), m.group(5)
    if owner and this and (owner.lower(), name.lower()) != this:
        forms = [re.escape(f"{owner}/{name}#{num}")]
        if owner.lower() == this[0]:
            forms.append(re.escape(f"{name}#{num}"))
        if re.fullmatch(r"(?i)`?(?:" + "|".join(forms) + r")`?", text):
            return None
        return f"link text {text!r} should name the other repository: {owner}/{name}#{num}"
    want = "gh#" if kind == "issues" else "pr#"
    # The sigil alone is the link text, so a grep for it finds every citation in one form.
    if re.fullmatch(r"`?" + want + r"\d+`?", text):
        return None
    return f"link text {text!r} should be the sigil alone ({want}N)"


def owner_placeholder_warnings(repo: Path) -> list[str]:
    """Unfilled owner tokens, the same kind of warning as the LICENSE holder: never an error.

    An origin whose owner is not that placeholder had a real owner, so nothing here is reported. The image
    needle is built from two literals so this file does not itself contain it: scaffold copies this script
    into the repository it checks.
    """
    origin = origin_github(repo, lower=True)
    if origin is not None and origin[0] != "owner":
        return []
    found = []
    token = "@" + "OWNER"
    codeowners = repo / ".github" / "CODEOWNERS"
    if codeowners.is_file() and token in codeowners.read_text(encoding="utf-8", errors="replace"):
        found.append(f".github/CODEOWNERS: {token} is still a placeholder")
    needle = "ghcr.io/" + "owner/"
    raw_needle = needle.encode()
    hits = []
    for root, _, names in walk(repo, repo):
        for name in names:
            path = Path(root) / name
            if not path.is_file():
                continue
            try:
                raw = path.read_bytes()
            except OSError:
                continue
            if b"\0" in raw or raw_needle not in raw:
                continue
            hits.append(f"{path.relative_to(repo).as_posix()}: {needle} is still a placeholder")
    found.extend(sorted(hits))
    return found


def main() -> int:
    configure_stdio()
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("repo", nargs="?", default=".")
    ap.add_argument("--docs-dir", default=None, help="the documents folder (default: documentation; when given, "
                    "it must exist)")
    ap.add_argument("--allow", default="", help="comma-separated retired ids that may be cited undefined")
    ap.add_argument("--strict", action="store_true", help="citation-form warnings become errors")
    ap.add_argument("--sizes", action="store_true", help="print ~tokens per document")
    ap.add_argument("--extra", action="append", default=[], help="more root-level wiki files")
    a = ap.parse_args()
    repo = Path(a.repo).resolve()
    if not repo.is_dir():   # a mistyped path in a workflow would otherwise make the gate unable to fail
        print(f"check-docs: error: {repo} is not a directory, so there is nothing to check", file=sys.stderr)
        return 2
    if a.docs_dir is None:
        a.docs_dir = "documentation"   # the default may be absent: a repository with only a README is still checked
    elif not (repo / a.docs_dir).is_dir():
        print(f"check-docs: error: --docs-dir {a.docs_dir}: {repo / a.docs_dir} is not a directory",
              file=sys.stderr)
        return 2
    this = origin_repo(repo)

    files = [repo / f for f in ROOT_DOCS + a.extra if (repo / f).exists()]
    nested = sorted(nested_contracts(repo))
    files += nested + sorted(Path(r) / n for r, _, ns in walk(repo, repo / ".claude") for n in ns if n.endswith(".md"))
    ddir = repo / a.docs_dir
    if ddir.is_dir():
        files += sorted(p for p in ddir.rglob("*.md") if "supporting" not in p.relative_to(ddir).parts[:1])
    files = list(dict.fromkeys(files))
    if not files:
        print(f"check-docs: error: {repo} holds no wiki file to check: no {', '.join(ROOT_DOCS + a.extra)}, no "
              f"nested AGENTS.md, no Markdown under .claude/ and none linted under {a.docs_dir.strip('/')}/",
              file=sys.stderr)
        return 2

    errors, warnings, style = [], [], []
    defined, cited = set(), {}
    listed: dict[Path, set[str]] = {}   # directory -> the names it really holds
    anchors: dict[Path, set[str]] = {}  # Markdown file -> its anchors

    def anchors_in(path: Path) -> set[str]:
        if path not in anchors:
            anchors[path] = anchors_of(strip_code(path.read_text(encoding="utf-8", errors="replace"))[0])
        return anchors[path]

    illustrative = pattern_list(ddir / ILLUSTRATIVE)
    ok_names, ok_files = placeholders_ok(ddir / PLACEHOLDERS_OK)
    linted = [f.relative_to(repo).as_posix() for f in files]
    for written, p in ok_files:   # a stale or misspelt entry would otherwise do nothing, silently
        if not any(p.fullmatch(r) for r in linted):
            warnings.append(f"{a.docs_dir.strip('/')}/{PLACEHOLDERS_OK}: {written!r} is neither a NAME nor a pattern "
                            "matching a linted file, so it does nothing (a name is UPPER_CASE, with or without its "
                            "braces; a file is repository-relative, case-exact, with `*` for any run of characters)")
    for written, _ in illustrative:   # a listed path that has since been added is no longer illustrative
        if "*" not in written and real_path(repo, written.removeprefix("./"), listed) is not None:
            warnings.append(f"{a.docs_dir.strip('/')}/{ILLUSTRATIVE}: {written} is in the repository now; remove "
                            "the line, so a later deletion of it fails the cited-path check")
    for f in files:
        rel = f.relative_to(repo).as_posix()
        raw = f.read_text(encoding="utf-8", errors="replace")
        text, unclosed = strip_code(raw)
        skip, open_ended = placeholder_ok_lines(raw) if PLACEHOLDER_OK in raw else (set(), [])
        for n in unclosed:
            warnings.append(f"{rel}:{n}: code fence opened here is never closed; the rest of the file is read as code"
                            + (f", and the {PLACEHOLDER_OK} before it exempts all of it from the template checks"
                               if n in open_ended else ""))
        if f.name == "AGENTS.md" or rel.startswith((f"{a.docs_dir}/agents/", ".claude/")):
            errors += cited_path_errors(repo, rel, text, a.docs_dir, illustrative, listed)
        for pos, dest in find_links(prose_for_links(text)):   # `[x](p)` in a code span is an example, not a link
            if SCHEME.match(dest.strip().strip("<>")):
                continue
            path, frag = link_parts(dest)
            where, target = f"{rel}:{line_of(text, pos)}", dest.strip().strip("<>")
            hit = f
            if path:
                base = repo if path.startswith("/") else f.parent   # GitHub reads /x from the repository root
                hit = real_path(base, path, listed)
                if hit is None:
                    case = " (the case differs from the name on disk)" if case_only(base, path, listed) else ""
                    errors.append(f"{where}: broken link -> {target}{case}")
                    continue
            if frag and hit.suffix.lower() == ".md" and hit.is_file() and not re.fullmatch(r"L\d+(?:-L\d+)?|:~:.*|user-content-.*", frag):
                if frag.lower() not in anchors_in(hit):
                    style.append(f"{where}: anchor #{frag} matches no heading in "
                                 f"{hit.relative_to(repo).as_posix() if hit.is_relative_to(repo) else target}")
        for m in DEF.finditer(text):
            defined.add(m.group(1).replace("‑", "-"))
        # "FR-13–FR-19 are reserved" (or retired) defines the whole range.
        for m in RANGE.finditer(text):
            for n in range(int(m.group(2)), int(m.group(3)) + 1):
                defined.add(f"{m.group(1)}{n}")
        if not any(p.fullmatch(rel) for _, p in ok_files):
            archive = f.is_relative_to(ddir) and archived(f.relative_to(ddir))
            left_errors, left_warnings = template_leftovers(rel, raw, archive, ok_names, skip)
            errors += left_errors
            warnings += left_warnings
        n = raw.count("<!-- guide:")
        if n:
            warnings.append(f"{rel}: {n} unfilled guide comment(s)")

        prose = INLINE.sub("", text)  # `code` holds examples, not citations
        linkable = prose_for_links(text)
        for m in TRACKER_LINK.finditer(linkable):
            problem = tracker_text_problem(m, this)
            if problem:
                style.append(f"{rel}:~{line_of(linkable, m.start())}: {problem}")
        for m in BARE.finditer(prose):
            if is_hex_colour(prose, m):
                continue
            style.append(f"{rel}:~{line_of(prose, m.start())}: bare {m.group(0)} — write gh#N or pr#N, as a link")
        # A sigil that is not the text of a link: findable by grep, but not clickable.
        unlinked = LINK_SPAN.sub(lambda m: " " * len(m.group(0)), prose)
        for m in SIGIL.finditer(unlinked):
            style.append(f"{rel}:~{line_of(unlinked, m.start())}: {m.group(0)} is not a link — "
                         f"write [{m.group(0)}](<repo-url>/{'issues' if m.group(1) == 'gh' else 'pull'}/{m.group(2)})")
        if rel.startswith(f"{a.docs_dir}/agents/") or rel.startswith(".claude/"):
            continue  # role contracts carry illustrative ids, not claims
        for m in IDS.finditer(prose):
            cited.setdefault(m.group(0).replace("‑", "-"), rel)

    allowed = {x.strip() for x in a.allow.split(",") if x.strip()}
    for i, where in sorted(cited.items()):
        if i not in defined and i not in allowed:
            errors.append(f"{where}: {i} is cited but defined nowhere (heading, **bold lead** or table row)")
    (errors if a.strict else warnings).extend(style)
    never_errors, never_warnings = never_overridable(repo, ddir, files, nested)
    errors += never_errors
    warnings += never_warnings
    errors += retired_errors(repo, ddir, nested)
    warnings += claude_shims(repo, nested)
    lic = repo / "LICENSE"
    if lic.is_file() and "[copyright holder: legal name]" in lic.read_text(encoding="utf-8", errors="replace"):
        warnings.append("LICENSE: the copyright holder's legal name is still a placeholder")
    warnings.extend(owner_placeholder_warnings(repo))

    if a.sizes:
        print("| Document | ~tok |")
        print("|---|---:|")
        for f in files:
            tok = len(f.read_text(encoding="utf-8", errors="replace")) / 4
            print(f"| {f.relative_to(repo).as_posix()} | {tok / 1000:.1f}K |")
        print()
    print(f"check-docs — {len(files)} wiki files, {len(defined)} ids defined, {len(cited)} cited")
    for w in warnings:
        print("  warn  " + w)
    for e in errors:
        print("  ERROR " + e)
    print("OK" if not errors else f"{len(errors)} error(s)")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
