#!/usr/bin/env python3
"""Mirror the repository agent skills from .codex/skills to .claude/skills.

Codex discovers repository skills in .codex/skills and Claude Code in
.claude/skills. A symbolic link between them is not checked out as a link on
Windows unless symlinks are enabled, so both folders hold real copies and
.codex/skills is the source of truth.

    python .github/scripts/sync_agent_skills.py          # update .claude/skills
    python .github/scripts/sync_agent_skills.py --check  # fail if they differ
"""

from __future__ import annotations

import argparse
import filecmp
import shutil
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
SOURCE = REPO_ROOT / ".codex" / "skills"
MIRROR = REPO_ROOT / ".claude" / "skills"


def relative_files(root: Path) -> set[Path]:
    if not root.is_dir():
        return set()
    return {path.relative_to(root) for path in root.rglob("*") if path.is_file()}


def find_differences() -> list[str]:
    if MIRROR.is_symlink() or (MIRROR.exists() and not MIRROR.is_dir()):
        return [f"{MIRROR.relative_to(REPO_ROOT)} is not a directory"]

    source_files = relative_files(SOURCE)
    mirror_files = relative_files(MIRROR)
    differences = [f"missing: {path.as_posix()}" for path in sorted(source_files - mirror_files)]
    differences += [f"extra: {path.as_posix()}" for path in sorted(mirror_files - source_files)]
    differences += [
        f"changed: {path.as_posix()}"
        for path in sorted(source_files & mirror_files)
        if not filecmp.cmp(SOURCE / path, MIRROR / path, shallow=False)
    ]
    return differences


def sync() -> None:
    if MIRROR.is_symlink() or (MIRROR.exists() and not MIRROR.is_dir()):
        MIRROR.unlink()
    elif MIRROR.exists():
        shutil.rmtree(MIRROR)
    shutil.copytree(SOURCE, MIRROR)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="report differences instead of fixing them")
    args = parser.parse_args()

    if not SOURCE.is_dir():
        print(f"error: {SOURCE.relative_to(REPO_ROOT)} does not exist", file=sys.stderr)
        return 2

    differences = find_differences()
    if args.check:
        if differences:
            print(".claude/skills is out of sync with .codex/skills:", file=sys.stderr)
            for difference in differences:
                print(f"  {difference}", file=sys.stderr)
            print("Run: python .github/scripts/sync_agent_skills.py", file=sys.stderr)
            return 1
        print(".claude/skills matches .codex/skills")
        return 0

    if differences:
        sync()
        print(f"Updated .claude/skills ({len(differences)} difference(s) fixed)")
    else:
        print(".claude/skills is already up to date")
    return 0


if __name__ == "__main__":
    sys.exit(main())
