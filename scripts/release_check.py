#!/usr/bin/env python3
"""Checks that a release tag, the project version and CHANGELOG.md agree.

Usage: python3 scripts/release_check.py --print-version
       python3 scripts/release_check.py --tag v1.2.3
"""

from __future__ import annotations

import argparse
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import plugin_meta  # noqa: E402

ROOT = plugin_meta.ROOT


def project_version() -> str:
    with open(os.path.join(ROOT, "Directory.Build.props"), encoding="utf-8") as f:
        m = re.search(r"<Version>\s*([^<\s]+)\s*</Version>", f.read())
    if not m:
        raise SystemExit("No <Version> in Directory.Build.props")
    return m.group(1)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--tag", help="release tag, e.g. v1.2.3")
    parser.add_argument("--print-version", action="store_true")
    args = parser.parse_args()

    version = project_version()
    if args.print_version:
        print(version)
        return 0

    errors = []
    tag_version = (args.tag or "").strip().lstrip("vV")
    if tag_version != version:
        errors.append(f"Tag {args.tag} does not match the version {version} in Directory.Build.props.")

    meta_version = plugin_meta.load().get("version", "")
    if meta_version != plugin_meta.jellyfin_version(version):
        errors.append(f"build.yaml has version {meta_version}, expected {plugin_meta.jellyfin_version(version)}.")

    with open(os.path.join(ROOT, "CHANGELOG.md"), encoding="utf-8") as f:
        if not re.search(r"^## \[" + re.escape(version) + r"\]", f.read(), re.M):
            errors.append(f"CHANGELOG.md has no section for {version}.")

    for error in errors:
        print(f"::error::{error}")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
