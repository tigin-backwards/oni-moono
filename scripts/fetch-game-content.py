#!/usr/bin/env python3
"""Fetches the stripped game (tools/GameStrip) that CI's game tests run on, and the e2e fixture
saves they load, from the private refs repository's release assets by the hashes in
ci/game-content.json and tests/e2e/fixtures.json.

    scripts/fetch-game-content.py game OUT [--build N] [--platform macos]
        the build's stripped install into OUT (an empty or missing folder): its archive, release
        TAG's asset, is downloaded, checked against its size and SHA-256, then unpacked (zstd
        and tar); with --platform macos the Mac build's stripped bundle, as
        OUT/OxygenNotIncluded.app
    scripts/fetch-game-content.py player OUT [--build N]
        the Mac build as Klei's own player runs it (tools/GameStrip strip-player: the Unity
        player, Mono and every texture kept, the banks' samples dropped), as
        OUT/OxygenNotIncluded.app, checked and unpacked as `game` is
    scripts/fetch-game-content.py banks OUT [--build N]
        the Mac build's FMOD banks with their samples (every StreamingAssets/*.bank as shipped),
        which the stripped bundles drop, as OUT/*.bank, checked and unpacked as `game` is: laid
        over a bundle's banks for the sound checks (docs/research/macos-metal.md §14)
    scripts/fetch-game-content.py shaders OUT [--build N]
        the Mac build's shader pack (tools/ShaderSurvey `pack`: every shader's Metal and GLCore
        programs) as the file OUT, checked against its size and SHA-256
    scripts/fetch-game-content.py saves NAME...
        the fixtures NAME... into tests/e2e/fixtures, through scripts/fixtures.py and its cache
    scripts/fetch-game-content.py --print-default-build [--platform macos]

Both download with `gh release download`: with the token in GH_TOKEN when it is set (CI's
GitHub App token), else the user's own gh login. The stripped game and the saves are private:
nothing here prints their contents, and CI keeps them in the runner's temporary folder only
(docs/DEVELOPMENT.md, "Game tests in CI").
"""

import argparse
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MANIFEST = os.path.join(ROOT, 'ci', 'game-content.json')
BUILD = re.compile(r'^[0-9]+$')
ASSET = re.compile(r'^oni-[0-9]+\.tar\.zst$')
MAC_ASSET = re.compile(r'^oni-[0-9]+-mac\.tar\.zst$')
SHADER_ASSET = re.compile(r'^shaders-[0-9]+-mac\.pack$')
PLAYER_ASSET = re.compile(r'^oni-[0-9]+-mac-player\.tar\.zst$')
BANKS_ASSET = re.compile(r'^oni-[0-9]+-mac-banks\.tar\.zst$')


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), os.path.join(ROOT, 'scripts', name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


fixtures = load('fixtures')


class ContentError(Exception):
    pass


def manifest():
    with open(MANIFEST, encoding='utf-8') as f:
        m = json.load(f)
    if m.get('schema') != 2:
        raise ContentError(f'game-content.json: unknown schema {m.get("schema")!r}')
    source = m.get('source', {})
    if source.get('kind') != 'github-release' or source.get('host') != 'github.com' or not fixtures.REPOSITORY.match(source.get('repository', '')):
        raise ContentError(f'game-content.json: unexpected source {source!r}')
    for build, entry in m.get('builds', {}).items():
        digest = entry.get('sha256', '')
        if not BUILD.match(build) or not fixtures.SHA256.match(digest):
            raise ContentError(f'game-content.json: build {build!r}: no archive SHA-256')
        if entry.get('tag') != f'game/{build}-{digest[:16]}':
            raise ContentError(f'game-content.json: build {build}: the tag must be game/{build}- and the hash\'s first 16 digits, not {entry.get("tag")!r}')
        if not ASSET.match(entry.get('asset', '')) or not isinstance(entry.get('size'), int) or entry['size'] <= 0:
            raise ContentError(f'game-content.json: build {build}: unexpected asset {entry.get("asset")!r} or size {entry.get("size")!r}')
    # The Mac build (docs/research/macos-metal.md §7): its stripped bundle and its shader pack, two
    # assets of one release named by the bundle archive's hash.
    for build, entry in m.get('macos', {}).get('builds', {}).items():
        digest = entry.get('sha256', '')
        if not BUILD.match(build) or not fixtures.SHA256.match(digest):
            raise ContentError(f'game-content.json: macos build {build!r}: no archive SHA-256')
        if entry.get('tag') != f'game/{build}-mac-{digest[:16]}':
            raise ContentError(
                f'game-content.json: macos build {build}: the tag must be game/{build}-mac- and the hash\'s first 16 digits, not {entry.get("tag")!r}'
            )
        shaders = entry.get('shaders', {})
        for asset, pattern in ((entry, MAC_ASSET), (shaders, SHADER_ASSET)):
            if (
                not pattern.match(asset.get('asset', ''))
                or not isinstance(asset.get('size'), int)
                or asset['size'] <= 0
                or not fixtures.SHA256.match(asset.get('sha256', ''))
            ):
                raise ContentError(f'game-content.json: macos build {build}: unexpected asset {asset.get("asset")!r}, size or SHA-256')
        # The bundle Klei's own player runs (§11) and the banks with their samples (§14),
        # optional: each a release of its own.
        for part, pattern in (('player', PLAYER_ASSET), ('banks', BANKS_ASSET)):
            got = entry.get(part)
            if got is None:
                continue
            digest = got.get('sha256', '')
            if (
                not fixtures.SHA256.match(digest)
                or got.get('tag') != f'game/{build}-mac-{part}-{digest[:16]}'
                or not pattern.match(got.get('asset', ''))
                or not isinstance(got.get('size'), int)
                or got['size'] <= 0
            ):
                raise ContentError(f'game-content.json: macos build {build}: unexpected {part} entry {got!r}')
    return m


def download(m, tag, asset, work, what):
    """Downloads release TAG's ASSET (a manifest entry with asset, size and sha256) into WORK and
    checks it; returns its path."""
    path = fixtures.gh_download(m['source']['repository'], tag, asset['asset'], work)
    if os.path.getsize(path) != asset['size'] or fixtures.sha256_file(path) != asset['sha256']:
        raise ContentError(f'{what}: the size or SHA-256 of {asset["asset"]} differs from the manifest; nothing written')
    return path


def entry_of(m, build, platform):
    builds = m['builds'] if platform == 'linux' else m.get('macos', {}).get('builds', {})
    # The macOS workflows' build: the macos section's own default, as a Mac build is archived
    # after the Linux one (or never, for a build they skip).
    build = build or (m['default_build'] if platform == 'linux' else m.get('macos', {}).get('default_build', m['default_build']))
    entry = builds.get(build)
    if entry is None:
        raise ContentError(f'{platform} build {build} is not in game-content.json (it has {", ".join(sorted(builds)) or "none"})')
    return build, entry


PARTS = {'player': "the original player's bundle", 'banks': 'the FMOD banks with their samples'}


def fetch_game(out, build, platform, part=None):
    """The build's stripped install, or with PART ('player' or 'banks') that release of the Mac
    build, unpacked into OUT."""
    m = manifest()
    build, entry = entry_of(m, build, platform)
    what = f'{platform} build {build}'
    if part:
        if part not in entry:
            raise ContentError(f'macos build {build} has no {part} entry in game-content.json')
        entry = dict(entry[part], game=entry['game'])
        what += f' ({PARTS[part]})'
    if os.path.isdir(out) and os.listdir(out):
        raise ContentError(f'{out} is not empty')
    with tempfile.TemporaryDirectory(prefix='game-content-') as work:
        archive = download(m, entry['tag'], entry, work, what)
        size = os.path.getsize(archive)
        os.makedirs(out, exist_ok=True)
        # The archive holds one folder (the build's), unpacked into OUT itself.
        with open(archive, 'rb') as f:
            unzstd = subprocess.Popen(['zstd', '-d', '-q', '-c'], stdin=f, stdout=subprocess.PIPE)
            tar = subprocess.Popen(['tar', '-x', '-C', out, '--strip-components=1', '--no-same-owner'], stdin=unzstd.stdout)
            unzstd.stdout.close()
            if unzstd.wait() or tar.wait():
                raise ContentError(f'build {build}: unpacking failed')
    print(f'game-content: {what} ({entry["game"]}) in {out}, {size / 1e6:.0f} MB fetched')


def fetch_shaders(out, build):
    m = manifest()
    build, entry = entry_of(m, build, 'macos')
    if os.path.exists(out):
        raise ContentError(f'{out} exists')
    with tempfile.TemporaryDirectory(prefix='game-content-') as work:
        path = download(m, entry['tag'], entry['shaders'], work, f'macos build {build} shaders')
        os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
        shutil.move(path, out)
    print(f'game-content: macos build {build} shader pack in {out}, {entry["shaders"]["size"] / 1e6:.1f} MB')


def fetch_saves(names):
    saves = fixtures.load_manifest()
    for name in names:
        _, entry = fixtures.lookup(saves, name)
        if entry is None or 'sha256' not in entry:
            raise ContentError(f'{name}: not a stored fixture in tests/e2e/fixtures.json')
    problems = fixtures.ensure(names, offline=False, log=print)
    if problems:
        raise ContentError('; '.join(f'{n}: {p}' for n, p in problems.items()))
    print(f'game-content: {len(names)} fixture(s) in tests/e2e/fixtures')


def main():
    if sys.argv[1:] == ['--print-default-build']:
        print(manifest()['default_build'])
        return 0
    if sys.argv[1:] == ['--print-default-build', '--platform', 'macos']:
        print(entry_of(manifest(), None, 'macos')[0])
        return 0
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('what', choices=['game', 'player', 'banks', 'shaders', 'saves'])
    parser.add_argument('args', nargs='+')
    parser.add_argument('--build')
    parser.add_argument('--platform', choices=['linux', 'macos'], default='linux')
    a = parser.parse_args()
    try:
        if a.what == 'game':
            if len(a.args) != 1:
                parser.error('game takes one OUT folder')
            fetch_game(a.args[0], a.build, a.platform)
        elif a.what in PARTS:
            if len(a.args) != 1:
                parser.error(f'{a.what} takes one OUT folder')
            fetch_game(a.args[0], a.build, 'macos', part=a.what)
        elif a.what == 'shaders':
            if len(a.args) != 1:
                parser.error('shaders takes one OUT file')
            fetch_shaders(a.args[0], a.build)
        else:
            fetch_saves(a.args)
    except (ContentError, fixtures.FixtureError, OSError) as e:
        print(f'fetch-game-content: {e}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
