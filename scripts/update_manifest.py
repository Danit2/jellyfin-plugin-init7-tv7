#!/usr/bin/env python3
"""Adds a release to manifest.json, the plugin repository file Jellyfin reads.

Usage: python3 scripts/update_manifest.py --version 1.2.3 --checksum <md5> --url <zip url>
                                          [--changelog-file notes.md] [--owner NAME] [--timestamp ISO]
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import plugin_meta  # noqa: E402

ROOT = plugin_meta.ROOT


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--checksum", required=True)
    parser.add_argument("--url", required=True)
    parser.add_argument("--changelog-file")
    parser.add_argument("--owner")
    parser.add_argument("--timestamp")
    parser.add_argument("--image-url", help="picture shown in Jellyfin's plugin catalog")
    parser.add_argument("--manifest", default=os.path.join(ROOT, "manifest.json"))
    args = parser.parse_args()

    meta = plugin_meta.load()
    version = plugin_meta.jellyfin_version(args.version)

    changelog = meta.get("changelog", "")
    if args.changelog_file and os.path.exists(args.changelog_file):
        with open(args.changelog_file, encoding="utf-8") as f:
            changelog = f.read().strip() or changelog

    manifest = []
    if os.path.exists(args.manifest):
        with open(args.manifest, encoding="utf-8") as f:
            text = f.read().strip()
            manifest = json.loads(text) if text else []

    entry = next((p for p in manifest if p.get("guid") == meta["guid"]), None)
    if entry is None:
        entry = {"guid": meta["guid"], "versions": []}
        manifest.append(entry)

    entry.update(
        {
            "name": meta["name"],
            "description": meta.get("description", ""),
            "overview": meta.get("overview", ""),
            "owner": args.owner or meta.get("owner", ""),
            "category": meta.get("category", "General"),
        }
    )
    if args.image_url:
        entry["imageUrl"] = args.image_url

    versions = [v for v in entry.get("versions", []) if v.get("version") != version]
    versions.insert(
        0,
        {
            "version": version,
            "changelog": changelog,
            "targetAbi": meta["targetAbi"],
            "sourceUrl": args.url,
            "checksum": args.checksum,
            "timestamp": args.timestamp or dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        },
    )
    entry["versions"] = versions

    with open(args.manifest, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)
        f.write("\n")

    print(f"manifest.json: {meta['name']} {version} added ({len(versions)} versions)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
