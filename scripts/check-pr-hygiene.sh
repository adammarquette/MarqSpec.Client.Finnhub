#!/usr/bin/env bash
# The rules a pull request must keep that no build or test catches (documentation/pr-workflow.md; root AGENTS.md).
# pr.yml runs it as the `PR hygiene` job on every pull request; run it locally before opening one.
#
#   bash scripts/check-pr-hygiene.sh
#
# It fails (exit 1), with one ::error:: annotation per finding, when:
#   * the head branch is not `<type>/<id>_<slug>` (`feature/12_export-csv`; `<type>` is feature or bug, as
#     scripts/claim.sh makes it). A dependabot/ or renovate/ branch is exempt from this and the body checks; a
#     claude/ branch, which agent sessions push, from this rule only (the owner's waiver, engineering-standards.md
#     deviation D7);
#   * the PR body has no `Closes #N` or `Related to #N` (Fixes and Resolves count too, as board-sweep.sh reads them);
#   * a commit in the PR carries an `Assisted-by:` trailer and the PR body has no `Assisted-by:` line;
#   * a commit in the PR is a `fixup!`, `squash!` or `amend!` left unfolded (git rebase --autosquash folds it);
#   * a tracked text file holds an unfilled scaffold placeholder: two braces round an UPPER_CASE name, optionally
#     with a `:suffix`. One inside a `code span` or a fenced block is an example, not a leftover, and is skipped.
# It warns (::warning::, never a failure) on each file still holding guide comments (an HTML comment opening with
# `guide:`): a fresh scaffold has them by design, until the documents are written.
# The branch, link and Assisted-by checks apply only to PRs into develop: a release PR (develop -> staging,
# staging -> master) links no issue and its head is develop or staging.
#
# Inputs, from the environment (pr.yml sets them; each has a local default):
#   GITHUB_HEAD_REF  the head branch            (default: the current branch)
#   GITHUB_BASE_REF  the base branch            (default: develop)
#   PR_BODY          the PR body, when given; else PR_NUMBER's body is read live with `gh pr view`, so a re-run of
#                    the job sees a body edited since. Neither set (a local run before the PR exists): the body
#                    checks are skipped with a note.
#   BASE_SHA, HEAD_SHA  the PR's commits are BASE_SHA..HEAD_SHA (default: origin/<base>..HEAD); CI needs the
#                    history, so pr.yml checks out with fetch-depth: 0.
#
# Exit status: 0 clean (warnings allowed) · 1 a rule is broken · 2 it could not check (no git repository, the
# commit range is not in the clone, the PR body could not be read).
set -uo pipefail

# The integration branch feature PRs target (pr-workflow.md, *Branches and merging*).
INTEGRATION=develop
# Files that hold a placeholder on purpose: the wiki checker describes the token it warns on, and the archived
# material (documentation/supporting/, documentation/wiki/sources/) is kept as received, as check-docs.py keeps it.
# A project that has its own double-brace templates adds their paths here, as git pathspecs.
EXCLUDE=(':!scripts/check-docs.py' ':!documentation/supporting/' ':!documentation/wiki/sources/')
# Two braces round an UPPER_CASE name with an optional `:suffix`: the scaffold's own form, its IF and END blocks too.
# Brackets, not escapes, so the same text works in git grep -E and in any awk.
TOKEN='[{][{][A-Z][A-Z0-9_]*(:[A-Za-z0-9_-]+)?[}][}]'

die() { echo "::error::check-pr-hygiene: $*" >&2; exit 2; }
fail=0
bad() { echo "::error${2:+ $2}::$1"; fail=1; }

top="$(git rev-parse --show-toplevel 2>/dev/null)" || die "not inside a git repository"
cd "$top" || die "cannot enter $top"

head_ref="${GITHUB_HEAD_REF:-$(git rev-parse --abbrev-ref HEAD 2>/dev/null)}"
base_ref="${GITHUB_BASE_REF:-$INTEGRATION}"
range="${BASE_SHA:-origin/$base_ref}..${HEAD_SHA:-HEAD}"
log="$(git log --format='%h%x09%s' "$range" 2>/dev/null)" \
  || die "cannot read the commits $range: fetch the base branch, or check out with fetch-depth: 0"
bodies="$(git log --format=%B "$range" 2>/dev/null)" || die "cannot read the commit messages of $range"

feature_pr=true
[ "$base_ref" = "$INTEGRATION" ] || feature_pr=false
case "$head_ref" in dependabot/*|renovate/*) feature_pr=false ;; esac
# Agent sessions push claude/ branches; the owner waived the name rule for them (deviation D7). The body checks stay.
branch_rule=$feature_pr
case "$head_ref" in claude/*) branch_rule=false ;; esac

# 1. The branch name: what claim.sh makes, so a claim is greppable by issue number (pr-workflow.md).
if $branch_rule && [[ ! "$head_ref" =~ ^(feature|bug)/[0-9]+_[a-z0-9][a-z0-9-]*$ ]]; then
  bad "branch '$head_ref' is not <type>/<id>_<slug> (feature/12_export-csv): claim with bash scripts/claim.sh <N>"
fi

# 2-3. The PR body: its issue link and its Assisted-by: line.
if $feature_pr; then
  body_known=true
  if [ -n "${PR_BODY+set}" ]; then
    body="$PR_BODY"
  elif [ -n "${PR_NUMBER:-}" ]; then
    body="$(gh pr view "$PR_NUMBER" --json body --jq .body)" || die "cannot read PR #$PR_NUMBER's body with gh"
  else
    body_known=false
    echo "note: no PR_BODY or PR_NUMBER, so the body's issue link and Assisted-by: line are not checked"
  fi
  if $body_known; then
    link='(^|[^[:alnum:]_])(close[sd]?|fix(e[sd])?|resolve[sd]?|related[[:blank:]]+to)[[:blank:]]*:?[[:blank:]]+'
    link+='(([[:alnum:]_.-]+/[[:alnum:]_.-]+)?#[0-9]+|https?://github\.com/[[:alnum:]_.-]+/[[:alnum:]_.-]+/issues/[0-9]+)'
    shopt -s nocasematch
    [[ "$body" =~ $link ]] || bad "the PR body links no issue: add 'Closes #N' (it completes the issue) or 'Related to #N' (a later PR will)"
    shopt -u nocasematch
    nl=$'\n'
    if [[ "$nl$bodies" == *"${nl}Assisted-by:"* && "$nl$body" != *"${nl}Assisted-by:"* ]]; then
      bad "a commit carries an Assisted-by: trailer, but the PR body has no 'Assisted-by: <tool>' line: end the body with one per tool"
    fi
  fi
fi

# 4. Fix-up commits never reach review: each is folded into the commit it fixes.
while IFS=$'\t' read -r sha subject; do
  case "$subject" in
    fixup!\ *|squash!\ *|amend!\ *)
      bad "commit $sha '$subject' is not folded in: GIT_SEQUENCE_EDITOR=: git rebase -i --autosquash origin/$base_ref" ;;
  esac
done <<< "$log"

# 5. Unfilled placeholders. git grep finds the candidate files in one pass; awk drops code and reports each token.
mapfile -t hits < <(git grep -I -l -E "$TOKEN" -- . "${EXCLUDE[@]}" 2>/dev/null)
if [ "${#hits[@]}" -gt 0 ]; then
  while IFS=$'\t' read -r file line token; do
    bad "$file:$line: unfilled placeholder $token" "file=$file,line=$line"
  done < <(awk -v re="$TOKEN" '
    FNR == 1 { fence = "" }
    {
      t = $0
      if (match(t, /^[ \t>]*(```|~~~)/)) {
        mark = substr(t, RSTART + RLENGTH - 3, 3)
        if (fence == "") fence = mark; else if (fence == mark) fence = ""
        next
      }
      if (fence != "") next
      gsub(/`[^`]*`/, "", t)
      while (match(t, re)) { printf "%s\t%d\t%s\n", FILENAME, FNR, substr(t, RSTART, RLENGTH); t = substr(t, RSTART + RLENGTH) }
    }' "${hits[@]}")
fi

# Leftover guide comments: a warning only. The marker is split so this file does not match itself.
guide='<!-- ''guide:'
while IFS=: read -r file n; do
  [ -n "$file" ] && echo "::warning file=$file::$n unfilled guide comment(s) in $file"
done < <(git grep -I -c -F "$guide" -- . "${EXCLUDE[@]}" 2>/dev/null)

if [ "$fail" -eq 0 ]; then echo "PR hygiene: clean"; fi
exit "$fail"
