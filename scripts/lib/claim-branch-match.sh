#!/usr/bin/env bash
# The one rule for "does this branch name claim issue <id>?", shared by scripts/claim.sh, scripts/board-sweep.sh
# and scripts/tests/claim.test.sh so the check and its proof cannot drift apart
# (documentation/pr-workflow.md, *Claim before you start*).
#
# A claim is a pushed branch whose name carries the issue number. The canonical shape is `<type>/<id>_<title>`,
# but a claim must hold whatever tool made the branch: `wip/<id>-…`, or a cloud agent whose harness names
# branches `<tool>/<words>-<id>-<suffix>`, with the id in the middle. So the id is matched as a whole number
# anywhere in the name, bounded by non-digits or the ends. The bounds matter in the other direction: `1731` and
# `7310` must never satisfy a check for `731`.
#
# Except under the prefixes bots push to, which never carry a claim and are full of numbers that are not issue
# ids: `dependabot/` and `renovate/` (a dependency's version, as in `dependabot/github_actions/actions/checkout-5`),
# `gh-readonly-queue/` (GitHub's merge queue: a PR number and a SHA) and `release-please--` (a release branch).
#
# Usage:  printf '%s\n' "$branch_names" | claim_branches_for <id>   # prints the names that claim <id>
#
# This file only defines a function and runs nothing, so a test can source it.

# Filters branch names on stdin, one per line, to those that claim issue <id>. Never fails: empty in, empty out.
claim_branches_for() {
    awk -v id="$1" '
        /^(dependabot\/|renovate\/|gh-readonly-queue\/|release-please--)/ { next }
        $0 ~ ("(^|[^0-9])" id "([^0-9]|$)")
    ' || true
}
