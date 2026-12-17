#!/usr/bin/env python3
"""Package Jellyfin plugin DLL, meta.json, ZIP archive, and update manifest.json."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import zipfile
from datetime import datetime, timezone
from pathlib import Path


def parse_build_yaml(path: Path) -> dict[str, str]:
    """Parse simple key-value pairs and block scalars from build.yaml using stdlib."""
    data: dict[str, str] = {}
    lines = path.read_text(encoding="utf-8").splitlines()
    i = 0
    while i < len(lines):
        line = lines[i]
        stripped = line.strip()
        if not stripped or stripped == "---" or stripped.startswith("#"):
            i += 1
            continue

        match = re.match(r"^([A-Za-z0-9_]+)\s*:\s*(.*)$", line)
        if not match:
            i += 1
            continue

        key, raw_value = match.group(1), match.group(2).strip()
        if raw_value == "|":
            block_lines: list[str] = []
            i += 1
            while i < len(lines) and (lines[i].startswith("  ") or lines[i].strip() == ""):
                block_lines.append(lines[i][2:] if lines[i].startswith("  ") else "")
                i += 1
            data[key] = "\n".join(block_lines).strip()
            continue

        if (raw_value.startswith('"') and raw_value.endswith('"')) or (
            raw_value.startswith("'") and raw_value.endswith("'")
        ):
            raw_value = raw_value[1:-1]
        data[key] = raw_value
        i += 1

    return data


def normalize_version(tag_or_version: str) -> str:
    """Normalize a tag like 'v1.0.1' or '1.0.1' to a 4-part Jellyfin version '1.0.1.0'."""
    cleaned = tag_or_version.strip().lstrip("vV")
    # Strip pre-release suffix if present for assembly/Jellyfin 4-part version
    cleaned = cleaned.split("-", 1)[0]
    parts = [p for p in cleaned.split(".") if p.isdigit()]
    if not parts:
        raise ValueError(f"Invalid version string: {tag_or_version!r}")
    while len(parts) < 4:
        parts.append("0")
    return ".".join(parts[:4])


def main() -> None:
    parser = argparse.ArgumentParser(description="Package Jellyfin plugin release assets.")
    parser.add_argument("--tag", required=True, help="Release tag (e.g. v1.0.1)")
    parser.add_argument("--dll", required=True, type=Path, help="Path to built Jellyfin.Plugin.Podcast.dll")
    parser.add_argument("--repository", required=True, help="GitHub repository (owner/repo)")
    parser.add_argument("--output-dir", default="release-assets", type=Path, help="Output directory")
    parser.add_argument("--manifest", default="manifest.json", type=Path, help="Path to manifest.json")
    parser.add_argument("--build-yaml", default="build.yaml", type=Path, help="Path to build.yaml")
    args = parser.parse_args()

    if not args.dll.is_file():
        raise FileNotFoundError(f"Plugin DLL not found: {args.dll}")

    meta_src = parse_build_yaml(args.build_yaml)
    version = normalize_version(args.tag)
    timestamp = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    owner = args.repository.split("/", 1)[0] if "/" in args.repository else meta_src.get("owner", "")

    args.output_dir.mkdir(parents=True, exist_ok=True)

    # 1. Copy standalone DLL asset
    dll_dest = args.output_dir / args.dll.name
    shutil.copy2(args.dll, dll_dest)

    # 2. Create meta.json and Jellyfin plugin ZIP archive
    meta_json = {
        "category": meta_src.get("category", "Metadata"),
        "changelog": meta_src.get("changelog", ""),
        "description": meta_src.get("description", ""),
        "guid": meta_src["guid"],
        "name": meta_src.get("name", "Podcast"),
        "overview": meta_src.get("overview", ""),
        "owner": owner,
        "targetAbi": meta_src.get("targetAbi", "10.11.0.0"),
        "timestamp": timestamp,
        "version": version,
    }

    zip_name = f"Jellyfin.Plugin.Podcast_{version}.zip"
    zip_path = args.output_dir / zip_name
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.write(args.dll, arcname=args.dll.name)
        zf.writestr("meta.json", json.dumps(meta_json, indent=2) + "\n")

    checksum = hashlib.md5(zip_path.read_bytes()).hexdigest()
    source_url = f"https://github.com/{args.repository}/releases/download/{args.tag}/{zip_name}"

    # 3. Update Jellyfin plugin repository manifest.json
    if args.manifest.is_file():
        manifest_data = json.loads(args.manifest.read_text(encoding="utf-8"))
    else:
        manifest_data = []

    plugin_entry = next(
        (item for item in manifest_data if item.get("guid", "").lower() == meta_src["guid"].lower()),
        None,
    )
    if plugin_entry is None:
        plugin_entry = {
            "guid": meta_src["guid"],
            "name": meta_src.get("name", "Podcast"),
            "description": meta_src.get("description", ""),
            "overview": meta_src.get("overview", ""),
            "owner": owner,
            "category": meta_src.get("category", "Metadata"),
            "versions": [],
        }
        manifest_data.append(plugin_entry)
    else:
        plugin_entry["name"] = meta_src.get("name", plugin_entry.get("name", "Podcast"))
        plugin_entry["description"] = meta_src.get("description", plugin_entry.get("description", ""))
        plugin_entry["overview"] = meta_src.get("overview", plugin_entry.get("overview", ""))
        plugin_entry["owner"] = owner
        plugin_entry["category"] = meta_src.get("category", plugin_entry.get("category", "Metadata"))

    new_version_entry = {
        "version": version,
        "changelog": meta_src.get("changelog", ""),
        "targetAbi": meta_src.get("targetAbi", "10.11.0.0"),
        "sourceUrl": source_url,
        "checksum": checksum,
        "timestamp": timestamp,
    }

    existing_versions = [
        v for v in plugin_entry.get("versions", []) if v.get("version") != version
    ]
    plugin_entry["versions"] = [new_version_entry, *existing_versions]

    args.manifest.write_text(json.dumps(manifest_data, indent=2) + "\n", encoding="utf-8")

    github_output = os.environ.get("GITHUB_OUTPUT")
    if github_output:
        with open(github_output, "a", encoding="utf-8") as fh:
            fh.write(f"version={version}\n")
            fh.write(f"dll_path={dll_dest.as_posix()}\n")
            fh.write(f"zip_path={zip_path.as_posix()}\n")


if __name__ == "__main__":
    main()
