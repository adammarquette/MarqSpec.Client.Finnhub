"""Shared git helpers, directory skips, GitHub origin parsing, and UTF-8 stdio for scripts.

This file is the scaffolding skill's own scripts/gitutil.py. The skill copies it into each repository it scaffolds,
and its sync keeps that copy in step, so a change belongs in the skill's copy, not here in a generated repository.
In a generated repository scripts/check-docs.py imports it, and so does scripts/data-model.py where there is one.
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path
from urllib.parse import urlsplit

# Where tree walks skip dependency and build output.
SKIP_DIRS_TREE = frozenset({".git", "node_modules", "bin", "obj", ".venv", "venv", "__pycache__", "external",
                            "dist", "build"})
SKIP_DIRS_INVENTORY = frozenset(SKIP_DIRS_TREE | {"vendor", "target", ".idea", ".vs"})
# .worktrees holds claim.sh's checkouts of this same repository; linting them would read every file twice.
SKIP_DIRS_WIKI = frozenset(SKIP_DIRS_TREE | {"vendor", "third_party", "target", ".next", ".nuxt", ".tox",
                                             ".mypy_cache", ".pytest_cache", ".worktrees"})
SKIP_DIRS_CS = frozenset({"bin", "obj", "node_modules", ".git", "TestResults"})

SKIP_DIRS = SKIP_DIRS_TREE  # for the skill's own handover.py and scaffold.py, which a generated repository lacks

# A remote on GitHub: the scp form (`git@github.com:owner/name`), or a URL with one of these schemes on one of these
# hosts. www. is an alias of github.com, and ssh. serves SSH on port 443.
GITHUB_HOSTS = ("github.com", "www.github.com", "ssh.github.com")
GITHUB_SCP = re.compile(r"(?:[^@/\s]+@)?(?:www\.|ssh\.)?github\.com:(.+)", re.I)
GITHUB_SCHEMES = ("https", "http", "ssh", "git", "git+https", "git+http", "git+ssh", "ssh+git")
GITHUB_PATH = re.compile(r"/?([^/\s]+)/([^/\s]+?)(?:\.git)?/?", re.I)
# A line of `git remote -v`: `name<TAB>url (fetch)`, and a partial clone's `[filter]` after that.
REMOTE_LINE = re.compile(r"\S+\s+(.+?)\s+\((?:fetch|push)\)(?:\s+\[.*\])?")


def configure_stdio(*, stderr_too: bool = False) -> None:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if stderr_too:
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")


def git(cwd: Path, *args: str, check: bool = True, data: bytes | None = None,
        env: dict | None = None) -> subprocess.CompletedProcess:
    kw: dict = {"capture_output": True, "check": check, "input": data}
    if env is not None:
        kw["env"] = {**os.environ, **env}
    return subprocess.run(["git", "-C", str(cwd), *args], **kw)


def git_text(cwd: Path, *args: str, **kwargs) -> str:
    return git(cwd, *args, **kwargs).stdout.decode("utf-8", "replace").strip()


def git_in_repo(repo_dir: Path, *args: str, check: bool = True) -> None:
    subprocess.run(["git", *args], cwd=repo_dir, check=check)


def is_git(path: Path) -> bool:
    return (path / ".git").exists()


def github_owner_repo(url: str, *, lower: bool = False) -> tuple[str, str] | None:
    """(owner, name) of a remote whose host is one of GITHUB_HOSTS, in any case; None for any other. That covers a
    lookalike (`notgithub.com`, `github.com.example`), another subdomain (`gist.`, `api.`), a local path that happens to
    hold the name, and an SSH host alias, which only ~/.ssh/config could resolve. Whitespace is refused first, as
    urlsplit() would drop a tab or a newline from inside the host."""
    if re.search(r"[\s\x00-\x1f]", url):
        return None
    scp = GITHUB_SCP.fullmatch(url)
    try:
        parts = urlsplit(url)
    except ValueError:   # a bracket it takes for an IPv6 host
        return None
    if scp:
        path = scp.group(1)
    elif parts.scheme in GITHUB_SCHEMES and parts.hostname in GITHUB_HOSTS:
        path = parts.path
    else:
        return None
    m = GITHUB_PATH.fullmatch(path)
    if not m:
        return None
    owner, name = m.group(1), m.group(2)
    return (owner.lower(), name.lower()) if lower else (owner, name)


def in_git_work_tree(path: Path) -> bool:
    """True when path is inside a repository (including a subdirectory with no local .git)."""
    try:
        return git(path, "rev-parse", "--is-inside-work-tree", check=False).returncode == 0
    except OSError:
        return False


def origin_github(repo: Path, *, lower: bool = False) -> tuple[str, str] | None:
    """(owner, name) from `git remote get-url origin`; git -C resolves a subdirectory to its repository."""
    if not in_git_work_tree(repo):
        return None
    try:
        r = git(repo, "remote", "get-url", "origin", check=False)
    except OSError:
        return None
    if r.returncode != 0:
        return None
    return github_owner_repo(r.stdout.decode().strip(), lower=lower)


def first_github_remote(repo: Path, *, lower: bool = False) -> tuple[str, str] | None:
    """The first GitHub remote in `git remote -v`, whatever the remote is named."""
    if not in_git_work_tree(repo):
        return None
    try:
        out = git(repo, "remote", "-v", check=False).stdout.decode("utf-8", errors="replace")
    except OSError:
        return None
    for line in out.splitlines():
        m = REMOTE_LINE.fullmatch(line)
        if m and (found := github_owner_repo(m.group(1), lower=lower)):
            return found
    return None


def withheld_test_pattern(stems: tuple[str, ...] | list[str]) -> re.Pattern[str]:
    return re.compile(r"(?:^|/)tests?/(?:test[-_])?(?:" + "|".join(map(re.escape, stems)) +
                      r")(?:[-_][\w-]*)?(?:[-_.]tests?)?\.\w+$")


def is_script_test(stems: list[str], rel: str) -> bool:
    return bool(stems) and withheld_test_pattern(stems).search(rel) is not None


def rmtree(path: Path) -> None:
    """Remove a folder, git's read-only object files included (Windows)."""

    def force(func, p, _exc):
        os.chmod(p, 0o700)
        func(p)

    if path.exists():
        if sys.version_info >= (3, 12):
            shutil.rmtree(path, onexc=force)
        else:
            shutil.rmtree(path, onerror=force)
