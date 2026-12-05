#!/usr/bin/env python3
"""Finds the OniMoono.exe a release ships: the previous release's, while the stub's sources are
the same (ARCHITECTURE §2, "The Windows executable"; docs/RELEASES.md, "Reproducibility"). The
exe's bytes depend on the MSVC toolset as well as its sources, and the runner image's toolset
changes; a new hash starts SmartScreen's and the antivirus' reputation afresh and loses Windows'
per-exe settings. So a release takes the exe of the newest published release whose commit has the
same stub sources (scripts/stub-lock.py's hash), and builds a new one only when none has.

    scripts/stub-reuse.py --repo OWNER/REPO --out EXE [--include-draft TAG]

The candidates are the published releases (no drafts, no pre-releases), newest first, back to the
first whose commit has no stub.lock (before the stub existed). The newest whose stub.lock records
the current sources, and whose sources hash to them, is the source: its Windows archive is
downloaded, verified with gh against attest.yml's provenance from master at the release's commit,
and its oni-moono/player/OniMoono.exe extracted to EXE and verified the same way. A failure there
fails this (exit 1), never falls back to a fresh build: that would change the hash. Exit 0 with
EXE written (reuse) or absent (no release matches: build a new one); either way the reason goes
to stdout and, on GitHub Actions, the job's summary (and the step's output "from": the tag, or
empty).

--include-draft TAG also takes that draft as the newest candidate (release.yml's dry run checks
the whole path on its own draft). Needs gh, signed in (GH_TOKEN), with attestations: read.
"""

import argparse
import hashlib
import importlib.util
import json
import os
import subprocess
import sys
import tempfile
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCK_PATH = "src/OniMoono.NativeHost/stub.lock"
EXE = "oni-moono/player/OniMoono.exe"
ZIP_SUFFIX = "-windows-x64.zip"


def _stub_lock():
    spec = importlib.util.spec_from_file_location("stub_lock", os.path.join(ROOT, "scripts", "stub-lock.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


stub_lock = _stub_lock()


class ReuseError(Exception):
    """The matching release's exe could not be had or verified: the release must not go on."""


class Gh:
    """The GitHub calls, through gh (tests stand in a fake)."""

    def __init__(self, repo):
        self.repo = repo
        self.signer = f"{repo}/.github/workflows/attest.yml"

    def _run(self, args, check=True):
        r = subprocess.run(["gh", *args], capture_output=True)
        if check and r.returncode != 0:
            raise ReuseError(f"gh {' '.join(args)}: {r.stderr.decode(errors='replace').strip()}")
        return r

    def releases(self):
        out = self._run(["api", f"repos/{self.repo}/releases?per_page=100", "--paginate", "--jq", ".[]"]).stdout
        return [json.loads(line) for line in out.decode().splitlines() if line.strip()]

    def commit(self, ref):
        return self._run(["api", f"repos/{self.repo}/commits/{ref}", "--jq", ".sha"]).stdout.decode().strip()

    def file_at(self, ref, path):
        """The file's bytes at ref, or None when the commit has no such file."""
        r = self._run(["api", "-H", "Accept: application/vnd.github.raw", f"repos/{self.repo}/contents/{path}?ref={ref}"], check=False)
        if r.returncode == 0:
            return r.stdout
        if b"404" in r.stderr or b"Not Found" in r.stderr:
            return None
        raise ReuseError(f"{path} at {ref}: {r.stderr.decode(errors='replace').strip()}")

    def download_asset(self, asset_id, dest):
        data = self._run(["api", "-H", "Accept: application/octet-stream", f"repos/{self.repo}/releases/assets/{asset_id}"]).stdout
        with open(dest, "wb") as f:
            f.write(data)

    def verify(self, path, commit):
        """gh attestation verify: attest.yml's provenance, from master at commit."""
        r = self._run(
            ["attestation", "verify", path, "-R", self.repo, "--signer-workflow", self.signer, "--source-ref", "refs/heads/master", "--source-digest", commit],
            check=False,
        )
        if r.returncode != 0:
            out = (r.stdout + r.stderr).decode(errors="replace").strip()
            raise ReuseError(f"{os.path.basename(path)} does not verify against {self.signer} at {commit[:12]}: {out}")


def candidates(releases, include_draft=None):
    """Published releases, newest first; with include_draft, that draft before them."""
    published = [r for r in releases if not r.get("draft") and not r.get("prerelease") and r.get("published_at")]
    published.sort(key=lambda r: r["published_at"], reverse=True)
    if include_draft:
        drafts = [r for r in releases if r.get("draft") and r.get("tag_name") == include_draft]
        if len(drafts) != 1:
            raise ReuseError(f"expected one draft {include_draft}, found {len(drafts)}")
        published.insert(0, drafts[0])
    return published


def select(gh, current, releases, include_draft=None, log=print):
    """(release, its commit) of the newest candidate with the current stub sources, or None."""
    for r in candidates(releases, include_draft):
        tag = r["tag_name"]
        # A draft has no tag yet: its target is the commit it was built from (release.yml).
        ref = r["target_commitish"] if r.get("draft") else tag
        lock = gh.file_at(ref, LOCK_PATH)
        if lock is None:
            log(f"{tag}: no stub.lock (before the stub); no earlier release has the stub")
            return None
        recorded = stub_lock.parse(lock.decode("utf-8", errors="replace"))[0]
        if recorded != current:
            log(f"{tag}: other stub sources ({(recorded or 'none')[:16]})")
            continue
        commit = r["target_commitish"] if r.get("draft") else gh.commit(tag)
        # The record against the sources themselves, at that commit.
        actual = stub_lock.sources_hash_of(lambda rel, commit=commit: gh.file_at(commit, rel))
        if actual != current:
            raise ReuseError(f"{tag}: stub.lock records the current sources, but its sources hash to {actual}")
        log(f"{tag}: the same stub sources ({current[:16]}), commit {commit[:12]}")
        return r, commit
    log("no published release has the stub's sources")
    return None


def fetch_exe(gh, release, commit, out):
    """The release's verified Windows archive's OniMoono.exe, verified itself, to out."""
    tag = release["tag_name"]
    zips = [a for a in release.get("assets", []) if a["name"].startswith("oni-moono-") and a["name"].endswith(ZIP_SUFFIX)]
    if len(zips) != 1:
        raise ReuseError(f"{tag}: expected one Windows archive, found {[a['name'] for a in zips]}")
    with tempfile.TemporaryDirectory() as work:
        archive = os.path.join(work, zips[0]["name"])
        gh.download_asset(zips[0]["id"], archive)
        gh.verify(archive, commit)
        try:
            with zipfile.ZipFile(archive) as z:
                data = z.read(EXE)
        except (KeyError, zipfile.BadZipFile) as e:
            raise ReuseError(f"{tag}: no {EXE} in {zips[0]['name']}: {e}") from e
        if not data.startswith(b"MZ"):
            raise ReuseError(f"{tag}: {EXE} is not a PE file")
        os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
        with open(out, "wb") as f:
            f.write(data)
    gh.verify(out, commit)
    return hashlib.sha256(data).hexdigest()


def run(gh, out, current, include_draft=None, log=print):
    """(tag, note) after writing out from the matching release tag; (None, note) when none matches."""
    if os.path.exists(out):
        os.remove(out)
    found = select(gh, current, gh.releases(), include_draft, log)
    if found is None:
        return None, f"OniMoono.exe: built from this commit; no earlier release has its stub sources ({current[:16]})"
    release, commit = found
    digest = fetch_exe(gh, release, commit, out)
    return release["tag_name"], (
        f"OniMoono.exe: {release['tag_name']}'s (SHA-256 {digest}), the same stub sources ({current[:16]}); "
        f"its archive and exe verified against attest.yml's provenance from master at {commit[:12]}"
    )


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--include-draft")
    a = ap.parse_args(argv)
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    lines = []

    def log(line):
        print(f"stub-reuse: {line}")
        lines.append(line)

    current = stub_lock.sources_hash()
    try:
        tag, note = run(Gh(a.repo), a.out, current, a.include_draft, log)
    except ReuseError as e:
        print(f"::error::stub-reuse: {e}")
        if summary:
            with open(summary, "a", encoding="utf-8") as f:
                f.write(f"**stub-reuse FAILED**: {e}\n\n")
        return 1
    print(f"stub-reuse: {note}")
    if os.environ.get("GITHUB_OUTPUT"):
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
            f.write(f"from={tag or ''}\n")
    if summary:
        with open(summary, "a", encoding="utf-8") as f:
            f.write(f"**{note}**\n\n" + "".join(f"- {line}\n" for line in lines) + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
