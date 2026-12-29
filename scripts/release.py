#!/usr/bin/env python3
"""Builds, signs and checks a release of the current commit, and publishes it with --publish.

Runs on a Mac with Xcode, both Rust targets for macOS, makensis, gh and the signing keys in gopass. The
Windows app comes from the CI run of the same commit. The version is the one in Cargo.toml.
"""
import argparse
import base64
import hashlib
import json
import os
import plistlib
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from email.utils import format_datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
REPOSITORY = "oana-ffg/eddamarkdown"
TEAM = "RY297J6VR2"
CERTIFICATE = "apple/developer-id-application/certificate"
SIGNING_KEY = "apple/developer-id-application/private-key"
NOTARY_KEY = "apple/app-store-connect/ratatoskr-notarization/private-key"
UPDATE_KEY = "eddamarkdown/release/sparkle-eddsa-private-key"
LARGEST_APP = 5_000_000
SPARKLE = "http://www.andymatuschak.org/xml-namespaces/sparkle"
WINDOWS_FILES = {
    "EddaMarkdown.exe", "EddaMarkdown.exe.config", "ICSharpCode.AvalonEdit.dll", "edda_core.dll",
    "LICENSE", "THIRD_PARTY_NOTICES.txt",
}


def run(*command, folder=ROOT, **options):
    subprocess.run([str(part) for part in command], cwd=folder, check=True, **options)


def output(*command, data=None):
    return subprocess.run(
        [str(part) for part in command], cwd=ROOT, check=True, input=data, stdout=subprocess.PIPE).stdout


def commit_to_release():
    """The current commit, if it is what everybody can see."""
    if output("git", "status", "--porcelain"):
        sys.exit("There are uncommitted changes.")
    commit = output("git", "rev-parse", "HEAD").decode().strip()
    if output("git", "ls-remote", "origin", "refs/heads/main").decode().split()[:1] != [commit]:
        sys.exit("The current commit is not the main branch on GitHub.")
    return commit


def check_size(files):
    size = sum(path.stat().st_size for path in files if path.is_file() and not path.is_symlink())
    if size >= LARGEST_APP:
        sys.exit(f"The installed app would have {size:,} bytes, and it has to stay below {LARGEST_APP:,}.")


def build_mac_app(source, signing_tool, folder):
    """Returns the archive of the signed and notarized app."""
    run("mac/build.sh", folder=source, env=os.environ | {"ARCHS": "arm64 x86_64"})
    app = source / "mac/build/EddaMarkdown.app"
    sparkle = app / "Contents/Frameworks/Sparkle.framework"
    certificate = folder / "certificate.cer"
    run("gopass", "fscopy", CERTIFICATE, certificate)
    run(sys.executable, signing_tool, "sign", "--certificate", certificate, "--signing-key-entry", SIGNING_KEY,
        "--team-id", TEAM,
        "--target", sparkle / "Versions/B/Autoupdate", "org.sparkle-project.Autoupdate",
        "--target", sparkle / "Versions/B/Updater.app", "org.sparkle-project.Sparkle.Updater",
        "--target", sparkle, "org.sparkle-project.Sparkle",
        "--target", app, "com.firefungames.eddamarkdown")
    archive = folder / "EddaMarkdown-mac.zip"
    pack(app, archive)
    run(sys.executable, signing_tool, "notarize", "--path", archive, "--notary-entry", NOTARY_KEY,
        "--log", folder / "notarization.json")
    run("xcrun", "stapler", "staple", app)
    run("codesign", "--verify", "--deep", "--strict", app)
    run("spctl", "--assess", "--type", "execute", app)
    if set(output("lipo", "-archs", app / "Contents/MacOS/EddaMarkdown").decode().split()) != {"arm64", "x86_64"}:
        sys.exit("The Mac app does not run on all Macs.")
    check_size(app.rglob("*"))
    # Again, now with Apple's ticket in it.
    archive.unlink()
    pack(app, archive)
    return archive


def pack(app, archive):
    run("ditto", "-c", "-k", "--sequesterRsrc", "--keepParent", app, archive)


def build_windows_installer(source, commit, version, folder):
    """Returns the installer for the Windows app that CI built and tested from this commit."""
    runs = json.loads(output(
        "gh", "run", "list", "--repo", REPOSITORY, "--workflow", "ci.yml", "--event", "push", "--branch", "main",
        "--commit", commit, "--json", "databaseId,conclusion"))
    if [entry["conclusion"] for entry in runs] != ["success"]:
        sys.exit(f"CI has not passed for {commit}: {runs}")
    app = folder / "windows"
    run("gh", "run", "download", runs[0]["databaseId"], "--repo", REPOSITORY, "--name", "windows-app", "--dir", app)
    files = {str(path.relative_to(app)) for path in app.rglob("*")}
    if files != WINDOWS_FILES:
        sys.exit(f"The Windows app has unexpected files: {sorted(files ^ WINDOWS_FILES)}")
    check_size(app.iterdir())
    installer = folder / f"EddaMarkdown-{version}-setup.exe"
    run("makensis", "-V2", "-WX", f"-DVERSION={version}", f"-DSOURCE={app}", f"-DOUTPUT={installer}",
        source / "windows/installer.nsi")
    return installer


def update_key(public):
    """The private key of the public one that the apps have."""
    key = output("gopass", "show", "-o", UPDATE_KEY).strip()
    seed = base64.b64decode(key, validate=True)
    der = output(
        "openssl", "pkey", "-inform", "DER", "-pubout", "-outform", "DER",
        data=bytes.fromhex("302e020100300506032b657004220420") + seed)
    if base64.b64encode(der[-32:]).decode() != public:
        sys.exit("The update key in gopass is not the one that the apps trust.")
    return key


def signature(source, path, key):
    tool = source / "mac/.build/artifacts/sparkle/Sparkle/bin/sign_update"
    signed = output(tool, "--ed-key-file", "-", "-p", path, data=key + b"\n").decode().strip()
    output(tool, "--verify", "--ed-key-file", "-", path, signed, data=key + b"\n")
    return signed


def write_mac_feed(path, archive, version, minimum, signed):
    ET.register_namespace("sparkle", SPARKLE)
    feed = ET.Element("rss", version="2.0")
    channel = ET.SubElement(feed, "channel")
    ET.SubElement(channel, "title").text = "EddaMarkdown"
    item = ET.SubElement(channel, "item")
    ET.SubElement(item, "title").text = f"EddaMarkdown {version}"
    ET.SubElement(item, "pubDate").text = format_datetime(datetime.now(timezone.utc))
    ET.SubElement(item, "link").text = f"https://github.com/{REPOSITORY}/releases/tag/v{version}"
    ET.SubElement(item, f"{{{SPARKLE}}}version").text = version
    ET.SubElement(item, f"{{{SPARKLE}}}minimumSystemVersion").text = minimum
    ET.SubElement(item, "enclosure", {
        "url": f"https://github.com/{REPOSITORY}/releases/download/v{version}/{archive.name}",
        "length": str(archive.stat().st_size),
        "type": "application/octet-stream",
        f"{{{SPARKLE}}}edSignature": signed,
    })
    ET.indent(feed)
    ET.ElementTree(feed).write(path, encoding="utf-8", xml_declaration=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--signing-tool", type=Path, required=True,
                        help="scripts/macos_signing.py from https://github.com/oana-ffg/vardr")
    parser.add_argument("--notes", type=Path, required=True, help="Markdown file that says what is new")
    parser.add_argument("--publish", action="store_true", help="create the release on GitHub")
    options = parser.parse_args()

    notes = options.notes.read_text(encoding="utf-8")
    commit = commit_to_release()
    folder = Path(tempfile.mkdtemp(prefix="eddamarkdown-release-"))
    # Nobody else works in this copy while it builds.
    source = folder / "source"
    run("git", "clone", "--quiet", "--no-local", ROOT, source)
    run("git", "checkout", "--quiet", "--detach", commit, folder=source)
    version = re.search(r'^version = "(.+)"', (source / "Cargo.toml").read_text(encoding="utf-8"), re.MULTILINE)[1]
    # The tag of this commit may be from an attempt that failed right after it.
    if output("git", "ls-remote", "origin", f"refs/tags/v{version}").decode().split()[:1] not in ([], [commit]):
        sys.exit(f"There is a version {version} already. Change it in Cargo.toml.")
    information = plistlib.loads((source / "mac/Info.plist").read_bytes())
    key = update_key(information["SUPublicEDKey"])
    installer = build_windows_installer(source, commit, version, folder)
    archive = build_mac_app(source, options.signing_tool.resolve(), folder)

    mac_feed = folder / "appcast.xml"
    write_mac_feed(mac_feed, archive, version, information["LSMinimumSystemVersion"], signature(source, archive, key))
    windows_feed = folder / "windows.json"
    windows_feed.write_text(json.dumps({
        "version": version,
        "sha256": hashlib.sha256(installer.read_bytes()).hexdigest(),
    }), encoding="utf-8")
    windows_signature = folder / "windows.json.sig"
    windows_signature.write_text(signature(source, windows_feed, key), encoding="utf-8")

    files = [archive, installer, mac_feed, windows_feed, windows_signature]
    for file in files:
        print(f"{file} ({file.stat().st_size:,} bytes)")
    if options.publish:
        if commit_to_release() != commit:
            sys.exit("The main branch changed during the build.")
        # GitHub refuses this if the tag exists for another commit.
        run("git", "push", "origin", f"{commit}:refs/tags/v{version}")
        run("gh", "release", "create", f"v{version}", *files, "--repo", REPOSITORY, "--verify-tag",
            "--title", f"EddaMarkdown {version}", "--notes", notes)


main()
