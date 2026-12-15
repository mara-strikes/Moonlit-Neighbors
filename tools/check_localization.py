#!/usr/bin/env python3
"""Localization consistency audit for Moonlit Neighbors.

Compares, in full (no spot checks):

  * message keys used in code: every literal Loc.M("...") / Loc.T("...")
    call site in the C# sources, plus the fallback table in
    Common/Systems/Loc.cs;
  * message keys shipped in Localization/en-US_Mods.MoonlitNeighbors.hjson
    under Mods.MoonlitNeighbors.Messages;
  * the English text on both sides: Loc.cs fallback text must match the
    en-US hjson text for the same key (drift check);
  * the Configs section of the hjson against the config classes in
    Common/Config: every [Header("...")] and public field of each
    ModConfig class must have an entry, and every hjson Configs entry
    must name a real class, header, or field (orphan check).

Exits 1 and prints every discrepancy when any check fails.
Run from anywhere:  python3 tools/check_localization.py
"""

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOC_CS = ROOT / "Common" / "Systems" / "Loc.cs"
HJSON = ROOT / "Localization" / "en-US_Mods.MoonlitNeighbors.hjson"
CONFIG_DIR = ROOT / "Common" / "Config"


def unescape_csharp(text):
    out = []
    i = 0
    while i < len(text):
        ch = text[i]
        if ch == "\\" and i + 1 < len(text):
            nxt = text[i + 1]
            out.append({"n": "\n", "t": "\t", "r": "\r", "0": "\0"}.get(nxt, nxt))
            i += 2
        else:
            out.append(ch)
            i += 1
    return "".join(out)


def unescape_hjson_quoted(text):
    # Quoted hjson strings follow JSON string rules for the texts used here.
    out = []
    i = 0
    while i < len(text):
        ch = text[i]
        if ch == "\\" and i + 1 < len(text):
            nxt = text[i + 1]
            out.append({"n": "\n", "t": "\t", "r": "\r", "b": "\b", "f": "\f"}.get(nxt, nxt))
            i += 2
        else:
            out.append(ch)
            i += 1
    return "".join(out)


def fallback_table():
    """Key -> English text from the Loc.cs fallback dictionary."""
    text = LOC_CS.read_text(encoding="utf-8")
    entries = {}
    for key, raw in re.findall(r'\["([A-Za-z0-9_]+)"\]\s*=\s*"((?:[^"\\]|\\.)*)"', text):
        entries[key] = unescape_csharp(raw)
    return entries


def call_site_keys():
    """Keys passed as string literals to Loc.M / Loc.T anywhere in the C#."""
    keys = set()
    pattern = re.compile(r'\bLoc\.(?:M|T)\(\s*"([A-Za-z0-9_]+)"')
    for path in sorted(ROOT.rglob("*.cs")):
        keys.update(pattern.findall(path.read_text(encoding="utf-8")))
    return keys


def split_hjson_sections(lines):
    """Yield (indent, key, value_text) for each 'Key: value' line."""
    for raw in lines:
        if not raw.strip() or raw.strip().startswith("//"):
            continue
        stripped = raw.lstrip("\t ")
        indent = len(raw) - len(stripped)
        m = re.match(r"([A-Za-z0-9_]+):\s?(.*)$", stripped)
        if m:
            yield indent, m.group(1), m.group(2)


def parse_hjson():
    """Parse the two sections this audit covers.

    Returns (messages, configs) where messages is key -> text and
    configs is class name -> {"headers": set, "fields": set,
    "scalars": set} (scalars = class-level leaf keys such as
    DisplayName).
    """
    lines = HJSON.read_text(encoding="utf-8").splitlines()
    entries = list(split_hjson_sections(lines))

    messages = {}
    configs = {}
    section = None        # "Messages" or "Configs"
    section_indent = None
    cur_class = None
    cur_field = None
    in_headers = False

    for indent, key, value in entries:
        if key in ("Messages", "Configs") and value.startswith("{"):
            section, section_indent = key, indent
            cur_class = cur_field = None
            in_headers = False
            continue
        if section is None:
            continue
        if indent <= section_indent and value.startswith("{"):
            section = None
            continue
        if indent <= section_indent:
            section = None
            continue
        if section == "Messages":
            if value.startswith('"'):
                end = value.rfind('"')
                messages[key] = unescape_hjson_quoted(value[1:end])
            else:
                messages[key] = value.strip()
        else:  # Configs
            if indent == section_indent + 1:
                cur_class = key
                configs[cur_class] = {"headers": set(), "fields": set(), "scalars": set()}
                cur_field = None
                in_headers = False
            elif cur_class is None:
                continue
            elif in_headers and indent == section_indent + 3:
                configs[cur_class]["headers"].add(key)
            elif key == "Headers" and value.startswith("{"):
                in_headers = True
                cur_field = None
            elif indent == section_indent + 2:
                # A field or scalar at class level also closes Headers.
                in_headers = False
                if value.startswith("{"):
                    cur_field = key
                    configs[cur_class]["fields"].add(key)
                else:
                    configs[cur_class]["scalars"].add(key)
            # Label/Tooltip leaves under a field need no bookkeeping.
    return messages, configs


def config_source_facts():
    """Class name -> (headers, fields) read from the config C# sources."""
    facts = {}
    for path in sorted(CONFIG_DIR.glob("*.cs")):
        text = path.read_text(encoding="utf-8")
        for m in re.finditer(r"class\s+(\w+)\s*:\s*ModConfig\b", text):
            facts.setdefault(m.group(1), {"headers": set(), "fields": set()})
        current = None
        for line in text.splitlines():
            cm = re.search(r"class\s+(\w+)\s*:\s*ModConfig\b", line)
            if cm:
                current = cm.group(1)
            if current is None:
                continue
            hm = re.search(r'\[Header\("([^"]+)"\)\]', line)
            if hm:
                facts[current]["headers"].add(hm.group(1))
            fm = re.search(
                r"^\s*public\s+(?!override\b|class\b|enum\b)"
                r"[\w<>\[\], ]+?\s+(\w+)\s*(?:=[^;]*)?;\s*$", line)
            if fm and "=>" not in line:
                facts[current]["fields"].add(fm.group(1))
    return facts


def main():
    problems = []

    fallback = fallback_table()
    calls = call_site_keys()
    source_keys = set(fallback) | calls
    messages, hjson_configs = parse_hjson()

    missing_in_hjson = sorted(source_keys - set(messages))
    orphan_in_hjson = sorted(set(messages) - source_keys)
    missing_fallback = sorted(calls - set(fallback))
    drift = sorted(
        k for k in set(fallback) & set(messages) if fallback[k] != messages[k])

    for k in missing_in_hjson:
        problems.append(f"MISSING in en-US hjson (used in code): {k}")
    for k in orphan_in_hjson:
        problems.append(f"ORPHAN in en-US hjson (no code use, no fallback): {k}")
    for k in missing_fallback:
        problems.append(f"MISSING fallback in Loc.cs (called but no fallback): {k}")
    for k in drift:
        problems.append(
            f"DRIFT {k}:\n  Loc.cs fallback: {fallback[k]!r}\n  en-US hjson:     {messages[k]!r}")

    facts = config_source_facts()
    cfg_missing = []
    cfg_orphan = []
    for cls, want in facts.items():
        have = hjson_configs.get(cls)
        if have is None:
            cfg_missing.append(f"{cls}: whole class missing from hjson Configs")
            continue
        for h in sorted(want["headers"] - have["headers"]):
            cfg_missing.append(f"{cls}.Headers.{h}")
        for f in sorted(want["fields"] - have["fields"]):
            cfg_missing.append(f"{cls}.{f}")
    for cls, have in hjson_configs.items():
        want = facts.get(cls)
        if want is None:
            cfg_orphan.append(f"{cls}: no such config class")
            continue
        for h in sorted(have["headers"] - want["headers"]):
            cfg_orphan.append(f"{cls}.Headers.{h}")
        for f in sorted(have["fields"] - want["fields"]):
            cfg_orphan.append(f"{cls}.{f}")
    for item in cfg_missing:
        problems.append(f"CONFIG MISSING in en-US hjson: {item}")
    for item in cfg_orphan:
        problems.append(f"CONFIG ORPHAN in en-US hjson: {item}")

    print(f"Messages: {len(source_keys)} source keys "
          f"({len(fallback)} fallback, {len(calls)} call-site), "
          f"{len(messages)} hjson keys")
    print(f"  missing in hjson: {len(missing_in_hjson)}  "
          f"orphan in hjson: {len(orphan_in_hjson)}  "
          f"missing fallback: {len(missing_fallback)}  "
          f"value drift: {len(drift)}")
    print(f"Configs: {len(facts)} classes in code, "
          f"{len(hjson_configs)} in hjson; "
          f"missing: {len(cfg_missing)}  orphan: {len(cfg_orphan)}")

    if problems:
        print("\nPROBLEMS:")
        for p in problems:
            print("  " + p)
        return 1
    print("Localization check passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
