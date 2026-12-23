#!/usr/bin/env python3
"""Structural sanity check for the C# sources.

This is NOT a build and does not type-check anything: the mod has no
root .csproj/.sln (tModLoader supplies the project), so a public CI
runner cannot compile it. What a runner CAN verify is that every C#
file is lexically well-formed at the level a small dedicated lexer
can prove:

  * balanced (), {} and [] outside comments, strings and char literals;
  * comments, string literals (regular, verbatim, interpolated) and
    char literals all terminate;
  * interpolated-string holes nest correctly.

The lexer understands // and /* */ comments, "..." strings with
escapes, @"..." verbatim strings, $"..." / $@"..." / @$"..."
interpolated strings with nested holes (including strings inside
holes), and 'x' char literals. Raw string literals (\"\"\"...\"\"\")
are not used in this repo; encountering one is reported as an
unsupported construct instead of being silently misread.

Exits 1 and prints every problem found.
Run from anywhere:  python3 tools/check_csharp_structure.py
"""

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


class LexError(Exception):
    pass


def check_file(path):
    text = path.read_text(encoding="utf-8")
    if '"""' in text:
        raise LexError("raw string literal found (unsupported by this checker)")
    stack = []  # openers in code: one of ( { [
    i = 0
    n = len(text)
    line = 1

    def err(msg):
        raise LexError(f"line {line}: {msg}")

    # String scanning is recursive: an interpolated string's hole is
    # code, which may contain further strings.
    def scan_code(stop_at_hole_close=False):
        nonlocal i, line
        hole_depth = 0
        while i < n:
            ch = text[i]
            if ch == "\n":
                line += 1
                i += 1
            elif ch == "/" and text[i + 1:i + 2] == "/":
                while i < n and text[i] != "\n":
                    i += 1
            elif ch == "/" and text[i + 1:i + 2] == "*":
                i += 2
                while i < n and text[i:i + 2] != "*/":
                    if text[i] == "\n":
                        line += 1
                    i += 1
                if i >= n:
                    err("unterminated block comment")
                i += 2
            elif ch == "\\" and text[i + 1:i + 2] == "t":
                err("literal backslash-t outside a string or comment")
            elif ch in "([{":
                if stop_at_hole_close and ch == "{":
                    hole_depth += 1
                stack.append(ch)
                i += 1
            elif ch in ")]}":
                if stop_at_hole_close and ch == "}" and hole_depth == 0:
                    return  # caller consumes the closing brace
                pairs = {")": "(", "]": "[", "}": "{"}
                if not stack or stack[-1] != pairs[ch]:
                    err(f"unbalanced closing {ch!r}")
                stack.pop()
                if stop_at_hole_close and ch == "}":
                    hole_depth -= 1
                i += 1
            elif ch == "'":
                i += 1
                while i < n and text[i] != "'":
                    if text[i] == "\n":
                        err("unterminated char literal")
                    i += 2 if text[i] == "\\" else 1
                if i >= n:
                    err("unterminated char literal")
                i += 1
            elif ch == '"' or (ch in "$@" and '"' in text[i:i + 3]):
                scan_string()
            else:
                i += 1
        if stop_at_hole_close:
            err("unterminated interpolated string hole")

    def scan_string():
        nonlocal i, line
        verbatim = False
        interpolated = False
        # Prefixes: ", @", $", $@", @$"
        if text[i] == "@":
            verbatim = True
            i += 1
            if text[i:i + 1] == "$":
                interpolated = True
                i += 1
        elif text[i] == "$":
            interpolated = True
            i += 1
            if text[i:i + 1] == "@":
                verbatim = True
                i += 1
        # text[i] is the opening quote now.
        i += 1
        while i < n:
            ch = text[i]
            if ch == "\n":
                if not verbatim:
                    err("unterminated string literal")
                line += 1
                i += 1
            elif not verbatim and ch == "\\":
                i += 2
            elif ch == '"':
                if verbatim and text[i + 1:i + 2] == '"':
                    i += 2  # "" escape inside a verbatim string
                else:
                    i += 1
                    return
            elif interpolated and ch == "{":
                if text[i + 1:i + 2] == "{":
                    i += 2  # {{ escape
                else:
                    i += 1
                    scan_code(stop_at_hole_close=True)
                    # scan_code stopped at the hole's closing brace.
                    i += 1
            elif interpolated and ch == "}":
                if text[i + 1:i + 2] == "}":
                    i += 2  # }} escape
                else:
                    err("single } in interpolated string")
            else:
                i += 1
        err("unterminated string literal")

    scan_code()
    if stack:
        raise LexError(f"unclosed openers at end of file: {''.join(stack)}")


def main():
    files = sorted(p for p in ROOT.rglob("*.cs") if ".git" not in p.parts)
    problems = []
    for path in files:
        try:
            check_file(path)
        except LexError as exc:
            problems.append(f"{path.relative_to(ROOT)}: {exc}")
        except UnicodeDecodeError as exc:
            problems.append(f"{path.relative_to(ROOT)}: not valid UTF-8 ({exc})")
    print(f"C# structure: checked {len(files)} files, {len(problems)} problems")
    for p in problems:
        print("  " + p)
    if problems:
        return 1
    print("C# structure check passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
