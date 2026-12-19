#!/usr/bin/env python3
"""Prints the CHANGELOG.md section of one version (used as release notes).

Usage: python3 scripts/changelog.py --version 1.2.3
"""

from __future__ import annotations

import argparse
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    version = args.version.strip().lstrip("vV")

    with open(os.path.join(ROOT, "CHANGELOG.md"), encoding="utf-8") as f:
        text = f.read()

    pattern = re.compile(r"^## \[" + re.escape(version) + r"(?:\.0)?\].*?$(.*?)(?=^## \[|\Z)", re.M | re.S)
    m = pattern.search(text)
    if not m:
        print(f"Version {version}. See CHANGELOG.md for details.")
        return 0

    section = m.group(1).strip()
    # Drop link reference definitions at the end of the file.
    section = re.sub(r"^\[[^\]]+\]:\s+\S+\s*$", "", section, flags=re.M).strip()
    print(section)
    return 0


if __name__ == "__main__":
    sys.exit(main())
