#!/usr/bin/env python3
"""Writes a release's moono-release.json: what the GitHub updater
(src/OniMoono.Host/Install/GitHubSource.cs, docs/INSTALL-MODES.md "GitHub install") reads first
from a release's tag, for each platform its archive and manifest with their sizes and SHA-256.

    python3 -I scripts/release-json.py --tag vYYYY.MM.DD.NN DIST            writes DIST/moono-release.json
    python3 -I scripts/release-json.py --check DIST                         checks it against DIST's files

DIST holds the release's archives and manifests (release.yml's digests job, after each archive
was checked against its manifest). Every platform of PLATFORMS must be there, named by the tag's
version. minimumSupportedBuild is workshop-item.py's MINIMUM_BUILD, the one the Workshop item's
mod_info.yaml gives, so both say the same game build. `capabilities` lists what the version
declares it can do (src/OniMoono.Host/Install/Capabilities.cs): the names of its
player/capabilities/ files, read from the manifests, which every platform must agree on. The file
is attested with the archives (attest.yml), and the dry run checks it against the draft's assets
(--check).
"""

import argparse
import hashlib
import importlib.util
import json
import os
import re
import sys

NAME = "moono-release.json"
PLATFORMS = ("windows-x64", "linux-x64", "osx-arm64")
TAG = re.compile(r"v([0-9]{4}\.[0-9]{2}\.[0-9]{2}\.[0-9]{2})")
CAPABILITY = re.compile(r"player/capabilities/([a-z0-9-]{1,64})")


def minimum_build():
    """workshop-item.py's MINIMUM_BUILD (loaded by path: -I leaves the scripts folder off sys.path)."""
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "workshop-item.py")
    spec = importlib.util.spec_from_file_location("workshop_item", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module.MINIMUM_BUILD


def digest(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def capabilities(manifest):
    """The capabilities a manifest's paths declare (player/capabilities/NAME), sorted."""
    names = set()
    with open(manifest, encoding="utf-8") as f:
        for line in f:
            m = CAPABILITY.fullmatch(line.rstrip("\r\n")[66:])
            if m:
                names.add(m.group(1))
    return sorted(names)


def describe(dist, tag):
    """moono-release.json's content for the assets in `dist`."""
    m = TAG.fullmatch(tag)
    if not m:
        sys.exit(f"release-json: the tag must be vYYYY.MM.DD.NN, not {tag!r}")
    version = m.group(1)
    platforms = {}
    declared = None
    for platform in PLATFORMS:
        archive = f"oni-moono-{version}-{platform}.zip"
        manifest = f"oni-moono-{version}-{platform}.SHA256SUMS"
        for name in (archive, manifest):
            if not os.path.isfile(os.path.join(dist, name)):
                sys.exit(f"release-json: {dist} has no {name}")
        platforms[platform] = {
            "archive": archive,
            "archiveSize": os.path.getsize(os.path.join(dist, archive)),
            "archiveSha256": digest(os.path.join(dist, archive)),
            "manifest": manifest,
            "manifestSha256": digest(os.path.join(dist, manifest)),
        }
        names = capabilities(os.path.join(dist, manifest))
        if declared is not None and names != declared:
            sys.exit(f"release-json: {manifest} declares the capabilities {names}, another platform's {declared}")
        declared = names
    return {"version": version, "tag": tag, "minimumSupportedBuild": minimum_build(), "capabilities": declared, "platforms": platforms}


def check(dist):
    """The problems of DIST's moono-release.json against DIST's files; [] when it matches."""
    with open(os.path.join(dist, NAME), encoding="utf-8") as f:
        info = json.load(f)
    tag = info.get("tag")
    if not isinstance(tag, str) or not TAG.fullmatch(tag) or info.get("version") != tag[1:]:
        return [f"its tag {tag!r} and version {info.get('version')!r} don't match"]
    want = describe(dist, tag)
    problems = []
    if info.get("minimumSupportedBuild") != want["minimumSupportedBuild"]:
        problems.append(f"minimumSupportedBuild {info.get('minimumSupportedBuild')} is not {want['minimumSupportedBuild']}")
    for platform, entry in want["platforms"].items():
        got = (info.get("platforms") or {}).get(platform)
        if got != entry:
            problems.append(f"{platform}: {got} is not the assets' {entry}")
    if info.get("capabilities") != want["capabilities"]:
        problems.append(f"capabilities {info.get('capabilities')} are not the manifests' {want['capabilities']}")
    if set(info.get("platforms") or {}) != set(PLATFORMS):
        problems.append(f"it names the platforms {sorted(info.get('platforms') or {})}")
    return problems


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--tag", help="the release's tag (writes the file)")
    parser.add_argument("--check", action="store_true", help="check the file against the assets instead")
    parser.add_argument("dist")
    args = parser.parse_args()
    if args.check:
        problems = check(args.dist)
        for p in problems:
            print(f"release-json: {NAME}: {p}", file=sys.stderr)
        if not problems:
            print(f"release-json: {NAME} names the assets' sizes and digests")
        return 1 if problems else 0
    if not args.tag:
        parser.error("--tag is needed to write the file")
    info = describe(args.dist, args.tag)
    with open(os.path.join(args.dist, NAME), "w", encoding="utf-8", newline="\n") as f:
        json.dump(info, f, indent=2)
        f.write("\n")
    print(f"release-json: {NAME} for {info['version']}, minimumSupportedBuild {info['minimumSupportedBuild']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
