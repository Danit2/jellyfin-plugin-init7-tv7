"""Reads build.yaml (the jprm plugin metadata) without needing PyYAML.

Supports the subset used in this repository: `key: value`, quoted values,
folded blocks (`key: >`) and simple lists (`key:` followed by `  - item`).
"""

from __future__ import annotations

import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def _unquote(value: str) -> str:
    value = value.strip()
    if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
        return value[1:-1]
    return value


def load(path: str | None = None) -> dict:
    path = path or os.path.join(ROOT, "build.yaml")
    with open(path, encoding="utf-8") as f:
        lines = f.read().splitlines()

    data: dict = {}
    i = 0
    while i < len(lines):
        line = lines[i]
        if not line.strip() or line.lstrip().startswith("#"):
            i += 1
            continue
        m = re.match(r"^([A-Za-z0-9_]+):\s*(.*)$", line)
        if not m:
            i += 1
            continue
        key, rest = m.group(1), m.group(2)
        if rest in (">", "|"):
            block = []
            i += 1
            while i < len(lines) and (lines[i].startswith(" ") or not lines[i].strip()):
                block.append(lines[i].strip())
                i += 1
            joiner = " " if rest == ">" else "\n"
            data[key] = joiner.join(b for b in block if b).strip()
            continue
        if rest == "":
            items = []
            i += 1
            while i < len(lines) and re.match(r"^\s+-\s+", lines[i]):
                items.append(_unquote(re.sub(r"^\s+-\s+", "", lines[i])))
                i += 1
            data[key] = items
            continue
        data[key] = _unquote(rest)
        i += 1
    return data


def jellyfin_version(version: str) -> str:
    """'v1.2.3' or '1.2.3' -> '1.2.3.0' (Jellyfin uses four parts)."""
    version = version.strip().lstrip("vV")
    parts = [p for p in version.split(".") if p != ""]
    if not parts or not all(p.isdigit() for p in parts):
        raise SystemExit(f"Invalid version: {version!r} (expected e.g. 1.2.3)")
    while len(parts) < 4:
        parts.append("0")
    return ".".join(parts[:4])
