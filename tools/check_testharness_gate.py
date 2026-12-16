#!/usr/bin/env python3
"""Pin the release gate for the rig-only TestHarness."""

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
path = ROOT / "Common" / "Debug" / "TestHarness.cs"
text = path.read_text(encoding="utf-8")

checks = {
    "OnWorldLoad gate": "public override void OnWorldLoad()\n\t\t{\n\t\t\tif (!Enabled)",
    "Run gate": "private static void Run()\n\t\t{\n\t\t\tif (!Enabled)",
    "PostUpdateWorld gate": "public override void PostUpdateWorld()\n\t\t{\n\t\t\tif (!Enabled)",
}

problems = []
for name, needle in checks.items():
    if needle not in text:
        problems.append(name)

if "private static bool Enabled =>" not in text:
    problems.append("HYSTEST_ENABLED property")
if 'Environment.GetEnvironmentVariable("HYSTEST_LAYOUT") ?? ""' not in text:
    problems.append("explicit HYSTEST_LAYOUT default")

if problems:
    print("TestHarness gate: FAIL")
    for problem in problems:
        print("  " + problem)
    sys.exit(1)

print("TestHarness gate: PASS")
