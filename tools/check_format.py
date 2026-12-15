#!/usr/bin/env python3
"""File/format checks for the code and localization files.

Scoped to the files the static CI owns (*.cs, *.py, *.hjson, *.yml):
  * valid UTF-8, LF line endings (no CRLF);
  * no trailing whitespace;
  * file ends with exactly the final newline (no missing newline,
    no trailing blank line);
  * C# files indent with tabs, never leading spaces (the repo's
    established style).

Exits 1 and prints every problem found.
Run from anywhere:  python3 tools/check_format.py
"""

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SUFFIXES = {".cs", ".py", ".hjson", ".yml"}


def main():
    files = sorted(
        p for p in ROOT.rglob("*")
        if p.is_file() and p.suffix in SUFFIXES and ".git" not in p.parts)
    problems = []
    for path in files:
        rel = path.relative_to(ROOT)
        raw = path.read_bytes()
        try:
            text = raw.decode("utf-8")
        except UnicodeDecodeError as exc:
            problems.append(f"{rel}: not valid UTF-8 ({exc})")
            continue
        if b"\r\n" in raw or b"\r" in raw:
            problems.append(f"{rel}: CR/CRLF line endings")
        if not text.endswith("\n"):
            problems.append(f"{rel}: no final newline")
        elif text.endswith("\n\n"):
            problems.append(f"{rel}: trailing blank line")
        for lineno, line in enumerate(text.split("\n"), 1):
            if line != line.rstrip(" \t"):
                problems.append(f"{rel}:{lineno}: trailing whitespace")
            if path.suffix == ".cs" and line.startswith(" "):
                problems.append(f"{rel}:{lineno}: leading-space indentation (use tabs)")
    print(f"Format: checked {len(files)} files, {len(problems)} problems")
    for p in problems:
        print("  " + p)
    if problems:
        return 1
    print("Format check passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
