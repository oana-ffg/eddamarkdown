#!/usr/bin/env python3
"""Writes THIRD_PARTY_NOTICES.txt from the crates that end up in the apps.

With --check, fails when the file is out of date instead.
"""
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TARGET = ROOT / "THIRD_PARTY_NOTICES.txt"
PLATFORMS = ["aarch64-apple-darwin", "x86_64-apple-darwin", "x86_64-pc-windows-msvc"]
# Notices for components that Cargo does not know about.
OTHERS = sorted((ROOT / "windows" / "licenses").glob("*.txt"))


def shipped_crates():
    """Every crate linked into the core on any platform, without build and test dependencies."""
    crates = {}
    for platform in PLATFORMS:
        command = ["cargo", "metadata", "--format-version=1", "--locked", "--filter-platform", platform]
        data = json.loads(subprocess.check_output(command, cwd=ROOT))
        packages = {package["id"]: package for package in data["packages"]}
        nodes = {node["id"]: node for node in data["resolve"]["nodes"]}
        waiting = list(data["workspace_members"])
        seen = set(waiting)
        while waiting:
            for dependency in nodes[waiting.pop()]["deps"]:
                normal = any(kind["kind"] is None for kind in dependency["dep_kinds"])
                if normal and dependency["pkg"] not in seen:
                    seen.add(dependency["pkg"])
                    waiting.append(dependency["pkg"])
        for identifier in seen - set(data["workspace_members"]):
            crates[identifier] = packages[identifier]
    return sorted(crates.values(), key=lambda crate: (crate["name"], crate["version"]))


def license_text(crate):
    folder = Path(crate["manifest_path"]).parent
    files = sorted(path for path in folder.iterdir() if path.name.upper().startswith(("LICENSE", "COPYING", "UNLICENSE")))
    # Every shipped crate offers MIT, so that text is enough where there is a choice.
    files = [path for path in files if "MIT" in path.name.upper()] or files
    if not files:
        sys.exit(f"{crate['name']} {crate['version']} has no license file")
    return "\n\n".join(path.read_text(encoding="utf-8").strip() for path in files)


def main():
    sections = [
        f"{crate['name']} {crate['version']} ({crate['license']})\n{crate['repository']}\n\n{license_text(crate)}"
        for crate in shipped_crates()
    ]
    sections += [path.read_text(encoding="utf-8").strip() for path in OTHERS]
    rule = "\n\n" + "-" * 80 + "\n\n"
    text = "EddaMarkdown includes these components." + rule + rule.join(sections) + "\n"
    if "--check" in sys.argv[1:]:
        if TARGET.read_text(encoding="utf-8") != text:
            sys.exit("THIRD_PARTY_NOTICES.txt is out of date. Run scripts/notices.py.")
    else:
        TARGET.write_text(text, encoding="utf-8", newline="\n")


main()
