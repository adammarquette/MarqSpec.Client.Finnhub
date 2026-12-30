#!/usr/bin/env bash
# Proves scripts/check-pr-hygiene.sh fails a pull request on each rule no build catches — a branch that is
# not <type>/<id>_<slug>, a body with no issue link or no Assisted-by: line when a commit carries one, an unfolded
# fixup! commit, an unfilled scaffold placeholder — and passes what the rules allow: a placeholder inside code, a
# dependabot branch, a claude/ branch's name (its body is still checked), a release PR, a leftover guide comment
# (a warning only).
#
# The commits are real, in a throwaway repository made once; each scenario only changes the environment the
# script reads (GITHUB_HEAD_REF, GITHUB_BASE_REF, PR_BODY or PR_NUMBER, BASE_SHA, HEAD_SHA) or one tracked file.
# gh is a stub, an exported shell function (CONTRIBUTING.md, *The template scripts' shell tests*). The placeholder
# tokens are assembled from $o and $c so this file holds none for the check itself to find.
set -uo pipefail

DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPT="$DIR/../check-pr-hygiene.sh"
# A subject that does not parse fails every refusal case for the wrong reason: check it is a program first.
if ! bash -n "$SCRIPT"; then echo "::error::FAIL  scripts/check-pr-hygiene.sh does not parse" >&2; exit 1; fi
REPO="$(mktemp -d)"
trap 'rm -rf "$REPO"' EXIT
o='{{'; c='}}'
fence='```'

# --- the repository: A (base) -> B0 (no trailer) -> B (Assisted-by: trailer) -> C (fixup!) ------------------------
cd "$REPO" || exit 1
g() { git -c core.autocrlf=false -c user.name=Test -c user.email=test@example.com -c commit.gpgsign=false "$@"; }
g init -q -b develop .
mkdir -p scripts documentation/supporting
printf '# Demo\n\nPlain prose.\n<!-- guide: say what it is -->\n' > README.md
printf 'In code, `%sNAME%s` is an example.\n\n%s\nname: %sNAME%s\n%s\n\nAfter the fence.\n' \
  "$o" "$c" "$fence" "$o" "$c" "$fence" > documentation/howto.md
printf '"""Warns on a leftover %sPLACEHOLDER%s."""\n' "$o" "$c" > scripts/check-docs.py
printf 'Kept as received: %sARCHIVED%s\n' "$o" "$c" > documentation/supporting/old.md
printf 'name: ci\n' > ci.yml
g add -A && g commit -q -m 'chore: base'
A="$(git rev-parse HEAD)"
g commit -q --allow-empty -m 'docs: a plain commit'
B0="$(git rev-parse HEAD)"
g commit -q --allow-empty -m 'feat: the thing' -m 'Assisted-by: Claude Code (claude-test)'
B="$(git rev-parse HEAD)"
g commit -q --allow-empty -m 'fixup! feat: the thing'
C="$(git rev-parse HEAD)"

gh() {
  if [ "$*" = "pr view 7 --json body --jq .body" ] && [ -z "${STUB_GH_FAIL:-}" ]; then printf '%s\n' "$STUB_BODY"; return 0; fi
  echo "gh: stub refused: $*" >&2; return 1
}
export -f gh

reset() {
  export GITHUB_HEAD_REF=feature/12_export-csv GITHUB_BASE_REF=develop BASE_SHA="$A" HEAD_SHA="$B"
  export PR_BODY=$'Does the thing.\r\n\r\nCloses #12\r\n\r\nAssisted-by: Claude Code (claude-test)'
  unset PR_NUMBER STUB_BODY STUB_GH_FAIL
}

fail=0
cases=0
out=""; rc=0
run() { out="$("$BASH" "$SCRIPT" 2>&1)"; rc=$?; }
ok()   { cases=$((cases + 1)); printf 'ok    %s\n' "$1"; }
bad()  { cases=$((cases + 1)); printf '::error::FAIL  %s\n' "$1"; fail=1; }
is_rc() { if [ "$rc" -eq "$1" ]; then ok "$2"; else bad "$2 -- exit $rc, wanted $1: $out"; fi; }
has()   { if [[ "$out" == *"$1"* ]]; then ok "$2"; else bad "$2 -- missing: $1 -- output: $out"; fi; }
lacks() { if [[ "$out" != *"$1"* ]]; then ok "$2"; else bad "$2 -- unexpected: $1 -- output: $out"; fi; }

# --- clean -----------------------------------------------------------------------------------------------------------
reset; run
is_rc 0 'a claimed branch, a linked body with its Assisted-by: line, folded commits and no placeholder pass'
has 'PR hygiene: clean' 'a clean PR says so'
has '::warning file=README.md::1 unfilled guide comment(s)' 'a leftover guide comment is a warning'
lacks 'NAME' 'a placeholder in a code span or a fenced block is an example, not a leftover'
lacks 'check-docs.py' 'the wiki checker, which names the token it warns on, is exempt'
lacks 'ARCHIVED' 'archived material is kept as received'

# --- the branch ------------------------------------------------------------------------------------------------------
reset; GITHUB_HEAD_REF=wip/foo; run
is_rc 1 'a branch that is not <type>/<id>_<slug> fails'
has "branch 'wip/foo' is not <type>/<id>_<slug>" 'the failure names the branch and the shape'
reset; GITHUB_HEAD_REF=claude/vigilant-galileo-u01xeq; run
is_rc 0 'a claude/ branch is exempt from the branch-name rule (deviation D7)'
lacks "is not <type>/<id>_<slug>" 'a claude/ branch gets no branch-name finding'
reset; GITHUB_HEAD_REF=claude/vigilant-galileo-u01xeq; PR_BODY=$'Does the thing.\n\nAssisted-by: Claude Code (claude-test)'; run
is_rc 1 'a claude/ branch still needs an issue link'
has "links no issue: add 'Closes #N'" 'the issue-link check still runs for a claude/ branch'
reset; GITHUB_HEAD_REF=claude/vigilant-galileo-u01xeq; PR_BODY='Closes #12'; run
is_rc 1 'a claude/ branch still needs the Assisted-by: line'
has "has no 'Assisted-by: <tool>' line" 'the Assisted-by: check still runs for a claude/ branch'
reset; GITHUB_HEAD_REF=claudeish/foo; run
is_rc 1 'only the claude/ prefix is exempt, not a branch that merely starts with claude'
reset; GITHUB_HEAD_REF=feature/claude/x; run
is_rc 1 'claude/ is exempt only at the start of the branch name, not inside it'
reset; GITHUB_HEAD_REF=bug/7_crash-on-save; run
is_rc 0 'a bug branch passes'
reset; GITHUB_HEAD_REF=dependabot/github_actions/actions-checkout-5; PR_BODY='Bumps actions/checkout.'; run
is_rc 0 'a dependabot branch is exempt from the branch and body checks'
reset; GITHUB_HEAD_REF=develop GITHUB_BASE_REF=staging; PR_BODY='Release 1.2.0'; run
is_rc 0 'a release PR (develop into staging) is exempt from the branch and body checks'

# --- the body --------------------------------------------------------------------------------------------------------
reset; PR_BODY=$'Does the thing.\n\nAssisted-by: Claude Code (claude-test)'; run
is_rc 1 'a body with no issue link fails'
has "links no issue: add 'Closes #N'" 'the failure says what to add'
reset; PR_BODY=$'related to #12\nAssisted-by: Claude Code (claude-test)'; run
is_rc 0 'Related to #N links, in any case'
reset; PR_BODY=$'Resolves https://github.com/o/r/issues/12\nAssisted-by: Claude Code (claude-test)'; run
is_rc 0 'an issue URL links'
reset; PR_BODY=$'This was silently resolved\n#12 lists why.\nAssisted-by: Claude Code (claude-test)'; run
is_rc 1 'a keyword that ends a line links nothing, as board-sweep.sh reads it'
reset; PR_BODY='Closes #12'; run
is_rc 1 'a body with no Assisted-by: line fails when a commit carries the trailer'
has "has no 'Assisted-by: <tool>' line" 'the failure names the missing line'
reset; PR_BODY='Closes #12'; HEAD_SHA="$B0"; run
is_rc 0 'no Assisted-by: line is needed when no commit carries the trailer'
reset; unset PR_BODY; export PR_NUMBER=7 STUB_BODY=$'Closes #12\nAssisted-by: Claude Code (claude-test)'; run
is_rc 0 'with PR_NUMBER the body is read live with gh pr view'
reset; unset PR_BODY; export PR_NUMBER=7 STUB_GH_FAIL=1; run
is_rc 2 'a body gh cannot read is no answer (exit 2), never a pass'

# --- the commits -----------------------------------------------------------------------------------------------------
reset; HEAD_SHA="$C"; run
is_rc 1 'an unfolded fixup! commit fails'
has "'fixup! feat: the thing' is not folded in" 'the failure names the commit'
has 'git rebase -i --autosquash origin/develop' 'and says how to fold it'
reset; BASE_SHA=0000000000000000000000000000000000000001; run
is_rc 2 'a commit range missing from the clone is no answer (exit 2)'
has 'fetch-depth: 0' 'and says how to fetch it'

# --- placeholders ----------------------------------------------------------------------------------------------------
cp README.md README.keep
printf 'Our product is %sPRODUCT_NAME%s.\n' "$o" "$c" >> README.md
printf 'name: ci\n%sIF:release%s\n' "$o" "$c" > ci.yml
reset; run
is_rc 1 'an unfilled placeholder in prose fails'
has "::error file=README.md,line=5::README.md:5: unfilled placeholder ${o}PRODUCT_NAME${c}" 'the annotation names the file, the line and the token'
has "unfilled placeholder ${o}IF:release${c}" 'an IF block left in a workflow fails too'
mv README.keep README.md
printf 'name: ci\n' > ci.yml

# A suite that silently stops early still prints no failure: hold it to the number of checks it makes.
EXPECTED_CASES=38
if [ "$((cases + 1))" = "$EXPECTED_CASES" ]; then ok "every case ran ($((cases + 1)) of $EXPECTED_CASES)"
else bad "every case ran ($((cases + 1)) of $EXPECTED_CASES)"; fi

if [ "$fail" -ne 0 ]; then
  printf '\nFAIL: check-pr-hygiene.sh does not fail each rule no build catches, or fails what the rules allow.\n' >&2
  exit 1
fi
printf '\nOK: check-pr-hygiene.sh fails each rule no build catches and passes what the rules allow (%s cases).\n' "$cases"
