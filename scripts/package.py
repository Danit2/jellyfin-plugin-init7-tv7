#!/usr/bin/env python3
"""Builds the plugin and packs it the way Jellyfin installs plugins: a zip with the DLL and meta.json.

Usage: python3 scripts/package.py --version 1.2.3 [--changelog-file notes.md] [--owner NAME]
Writes dist/<name>_<version>.zip and prints its MD5 checksum. In GitHub Actions the paths are
also written to $GITHUB_OUTPUT (zip, zip_name, checksum, version).
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import plugin_meta  # noqa: E402

ROOT = plugin_meta.ROOT
LOGO = os.path.join(ROOT, "images", "logo.png")
PROJECT = os.path.join(ROOT, "src", "Jellyfin.Plugin.Init7Tv7", "Jellyfin.Plugin.Init7Tv7.csproj")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True, help="e.g. 1.2.3 or v1.2.3")
    parser.add_argument("--changelog-file", help="text used as changelog in meta.json")
    parser.add_argument("--owner", help="owner shown in Jellyfin (default: build.yaml)")
    parser.add_argument("--output", default=os.path.join(ROOT, "dist"))
    parser.add_argument("--no-build", action="store_true", help="use an existing publish folder")
    args = parser.parse_args()

    meta = plugin_meta.load()
    version = plugin_meta.jellyfin_version(args.version)
    semver = ".".join(version.split(".")[:3])
    publish_dir = os.path.join(ROOT, "build", "publish")

    if not args.no_build:
        shutil.rmtree(publish_dir, ignore_errors=True)
        subprocess.run(
            [
                "dotnet", "publish", PROJECT,
                "--configuration", "Release",
                "--output", publish_dir,
                "--nologo",
                f"-p:Version={semver}",
                f"-p:AssemblyVersion={version}",
                f"-p:FileVersion={version}",
            ],
            check=True,
        )

    changelog = meta.get("changelog", "")
    if args.changelog_file and os.path.exists(args.changelog_file):
        with open(args.changelog_file, encoding="utf-8") as f:
            changelog = f.read().strip() or changelog

    timestamp = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    meta_json = {
        "category": meta.get("category", "General"),
        "changelog": changelog,
        "description": meta.get("description", ""),
        "guid": meta["guid"],
        "name": meta["name"],
        "overview": meta.get("overview", ""),
        "owner": args.owner or meta.get("owner", ""),
        "targetAbi": meta["targetAbi"],
        "timestamp": timestamp,
        "version": version,
        "status": "Active",
        "autoUpdate": True,
        "imagePath": "logo.png" if os.path.exists(LOGO) else "",
        "assemblies": [],
    }

    os.makedirs(args.output, exist_ok=True)
    slug = meta["name"].lower().replace(" ", "-")
    zip_name = f"{slug}_{version}.zip"
    zip_path = os.path.join(args.output, zip_name)
    if os.path.exists(zip_path):
        os.remove(zip_path)

    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
        for artifact in meta.get("artifacts", []):
            source = os.path.join(publish_dir, artifact)
            if not os.path.exists(source):
                raise SystemExit(f"Missing build output: {source}")
            z.write(source, artifact)
        if os.path.exists(LOGO):
            z.write(LOGO, "logo.png")
        z.writestr("meta.json", json.dumps(meta_json, indent=2, ensure_ascii=False))

    with open(zip_path, "rb") as f:
        checksum = hashlib.md5(f.read()).hexdigest()  # Jellyfin's plugin repositories use MD5

    with open(zip_path + ".md5", "w", encoding="utf-8") as f:
        f.write(f"{checksum}  {zip_name}\n")

    print(f"Package: {zip_path}")
    print(f"MD5:     {checksum}")

    github_output = os.environ.get("GITHUB_OUTPUT")
    if github_output:
        with open(github_output, "a", encoding="utf-8") as f:
            f.write(f"zip={zip_path}\nzip_name={zip_name}\nchecksum={checksum}\nversion={version}\ntimestamp={timestamp}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
