#!/usr/bin/env python3
"""Headless gate check for Common/Debug/TestHarness.cs (brief 20261215-2392).

Proves the no-flag half without a live Terraria rig:
  * Enabled covers every HYSTEST_* mode variable used in the file;
  * OnWorldLoad, Run and PostUpdateWorld each return before any
    other statement when Enabled is false, so with no HYSTEST_*
    env a world load schedules nothing and never clears town NPCs;
  * the town-NPC clear is unreachable on the no-flag path, and the
    default (layout-less) path is only reachable via HYSTEST_LAYOUT.

The with-env half (53-fixture stack) needs the live rig and a
built .tmod, neither available here; this script does not fake it.
Exit 1 on any failure. Run: python3 tools/check_testharness_gate.py
"""
import re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "Common" / "Debug" / "TestHarness.cs"
text = SRC.read_text(encoding="utf-8")
problems = []

def fail(msg):
    problems.append(msg)

# Every HYSTEST_* var read in the file.
vars_used = sorted(set(re.findall(r'"(HYSTEST_[A-Z_]+)"', text)))
if not vars_used:
    fail("no HYSTEST_* variables found; harness layout changed?")

# Enabled definition exists and references each mode property/var.
m = re.search(r"bool Enabled\s*=>\s*(.*?);", text, re.S)
if not m:
    fail("no Enabled gate property found")
else:
    body = m.group(1)
    # OR terms are order-independent; reject an unexpected term such as true.
    terms = [" ".join(term.split()) for term in body.split("||")]
    expected_terms = set()
    # Each mode var must be covered directly or via its property.
    mode_props = {}
    for pm in re.finditer(
        r'bool (\w+Mode)\s*=>\s*Environment\.GetEnvironmentVariable\("(HYSTEST_[A-Z_]+)"\)\s*(.*?);',
        text, re.S,
    ):
        predicate = " ".join(pm.group(3).split())
        if not re.fullmatch(r'== "1"|is "[^"]+"(?: or "[^"]+")*', predicate):
            fail(f"{pm.group(1)} must require an explicit opt-in value")
        mode_props[pm.group(2)] = pm.group(1)
    # HYSTEST_SOAK is read as a string property.
    soaks = re.search(r'string SoakStage\s*=>\s*Environment\.GetEnvironmentVariable\("(HYSTEST_SOAK)"\)\s*\?\?\s*"";', text)
    if soaks:
        mode_props["HYSTEST_SOAK"] = "SoakStage"
    for v in vars_used:
        if v == "HYSTEST_LAYOUT":
            layout = re.fullmatch(
                r'\(Environment\.GetEnvironmentVariable\("HYSTEST_LAYOUT"\)\s+is\s+'
                r'("shoebox"\s+or\s+"sky"\s+or\s+"underground"\s+or\s+"platform")\)',
                next((term for term in terms if '"HYSTEST_LAYOUT"' in term), ""),
            )
            if not layout or body.count('"HYSTEST_LAYOUT"') != 1:
                fail("Enabled must opt in only to the four named HYSTEST_LAYOUT values")
            else:
                expected_terms.add(layout.group(0))
        elif v in mode_props:
            term = "SoakStage.Length > 0" if v == "HYSTEST_SOAK" else mode_props[v]
            expected_terms.add(term)
            if term not in terms:
                fail(f"Enabled does not cover {v} via {mode_props[v]}")
        else:
            fail(f"unknown HYSTEST var {v}: add it to Enabled")
    if set(terms) != expected_terms or len(terms) != len(expected_terms):
        fail("Enabled contains unexpected or duplicate opt-in terms")

def first_statement_after(header_pat, name):
    m = re.search(header_pat, text)
    if not m:
        fail(f"{name} not found")
        return ""
    rest = text[m.end():]
    # first non-blank, non-comment token line
    for line in rest.splitlines():
        s = line.strip()
        if s and not s.startswith("//"):
            return s
    return ""

for header, name in [
    (r"public override void OnWorldLoad\(\)\s*\{", "OnWorldLoad"),
    (r"private static void Run\(\)\s*\{", "Run"),
    (r"public override void PostUpdateWorld\(\)\s*\{", "PostUpdateWorld"),
]:
    first = first_statement_after(header, name)
    if first != "if (!Enabled) return;":
        fail(f"{name}: first statement is {first!r}, expected 'if (!Enabled) return;'")

# The town-clearing loop exists (rig path) but only after Run's gate.
clear_at = text.find("townNPC) Main.npc[i].active = false")
if clear_at < 0:
    fail("town-NPC clear loop not found (rig default path changed?)")
else:
    gate_at = text.find("if (!Enabled) return;", text.find("private static void Run()"))
    if not (0 <= gate_at < clear_at):
        fail("town-NPC clear is not after Run's Enabled gate")

print(f"HYSTEST vars checked: {', '.join(vars_used)}")
if problems:
    for p in problems:
        print(f"FAIL: {p}")
    sys.exit(1)
print("PASS: no-flag path returns immediately in OnWorldLoad/Run/PostUpdateWorld; "
      "Enabled covers all HYSTEST_* vars; town-NPC clear unreachable without a flag.")
