#!/usr/bin/env bash
# One spelling of a path for scripts that compare paths or hand one to a native program
# (documentation/ci-setup.md, *Review verdicts*).
#
# Git Bash on Windows has three spellings of one file: `/c/Users/me/x` (what `pwd` prints), `/tmp/x` (a mount of
# the Windows temp directory) and `C:/Users/me/x`. Bash accepts all three, so a containment check that compares two
# spellings fails for a path that is inside the directory, while a native program such as gh.exe accepts only
# `C:/…`: it cannot open `/tmp/x`, and with MSYS path conversion off (as `ghapi` in post-verdict.sh has it) nothing
# converts for it. `cygpath -m` turns any of the three into the mixed form `C:/Users/me/x`, with forward slashes.
#
# Usage:  p=$(native_path "$path")
#
# Without `cygpath` (Linux, macOS) the path comes back unchanged, so nothing changes there; so too when cygpath
# fails, since an unconverted path is what the caller had before.
#
# This file only defines a function and runs nothing, so a test can source it.

# Prints <path> in the form a native program and a string comparison agree on. Never fails.
native_path() {
    if command -v cygpath >/dev/null 2>&1; then
        cygpath -m -- "$1" 2>/dev/null || printf '%s\n' "$1"
    else
        printf '%s\n' "$1"
    fi
}
