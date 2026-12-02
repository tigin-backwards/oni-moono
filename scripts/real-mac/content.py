#!/usr/bin/env python3
"""The private game content for the rented Mac, fetched on this machine with the user's own gh
login and copied over by scripts/real-mac/real-mac.sh, so no token ever reaches the Mac
(docs/research/macos-metal.md §19).

    content.py fetch CACHE [--build N] [--saves NAME,...] [--print]

Into CACHE (out of the repository: ~/.cache/oni-real-mac by default in real-mac.sh), each kept
until its hash changes:
- the Mac build's three archives of ci/game-content.json, as downloaded (zstd tars, unpacked on
  the Mac): `game` (the stripped bundle), `player` (the bundle Klei's player runs, every texture)
  and `banks` (the FMOD banks with their samples), each checked against its size and SHA-256;
- the game's reference assemblies (scripts/fetch-game-refs.py) as refs/;
- the fixture saves named (tests/e2e/fixtures.json, through scripts/fixtures.py's cache) in fixtures/;
- CACHE/SHA256SUMS: the archives' hashes, which the Mac checks again before unpacking.

--print lists what would be fetched and does nothing. The files are private: nothing here prints
their contents. Not part of the product."""

import argparse
import importlib.util
import os
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
PARTS = ('game', 'player', 'banks')
DEFAULT_SAVES = 'early-base,2minnow,U57'


def load(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), os.path.join(ROOT, 'scripts', name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def entries(manifest, build):
    """(part, tag, entry) of the Mac build's archives."""
    build = build or manifest['default_build']
    mac = manifest['macos']['builds'][build]
    found = [('game', mac['tag'], mac)]
    for part in ('player', 'banks'):
        found.append((part, mac[part]['tag'], mac[part]))
    return build, found


def fetch(cache, build, saves, dry):
    fgc = load('fetch-game-content')
    fixtures = fgc.fixtures
    manifest = fgc.manifest()
    build, found = entries(manifest, build)
    if not dry:
        os.makedirs(cache, exist_ok=True)
    sums = []
    for part, tag, entry in found:
        path = os.path.join(cache, entry['asset'])
        sums.append(f'{entry["sha256"]}  {entry["asset"]}  {part}')
        if os.path.exists(path) and os.path.getsize(path) == entry['size'] and fixtures.sha256_file(path) == entry['sha256']:
            print(f'content: {part} {entry["asset"]} already here ({entry["size"] / 1e6:.0f} MB)')
            continue
        print(f'content: {part} {entry["asset"]} ({entry["size"] / 1e6:.0f} MB) from {tag}')
        if dry:
            continue
        work = os.path.join(cache, '.download')
        shutil.rmtree(work, ignore_errors=True)
        os.makedirs(work)
        got = fgc.download(manifest, tag, entry, work, f'macos build {build} {part}')
        os.replace(got, path)
        shutil.rmtree(work, ignore_errors=True)
    refs = os.path.join(cache, 'refs')
    print(f'content: reference assemblies of build {build} into {refs}')
    if not dry:
        subprocess.run([sys.executable, '-I', os.path.join(ROOT, 'scripts', 'fetch-game-refs.py'), refs, '--reuse'], check=True)
    names = [n for n in saves.split(',') if n]
    print(f'content: fixtures {", ".join(names)}')
    if not dry:
        problems = fixtures.ensure(names, offline=False, log=print)
        if problems:
            raise SystemExit('content: ' + '; '.join(f'{n}: {p}' for n, p in problems.items()))
        dest = os.path.join(cache, 'fixtures')
        os.makedirs(dest, exist_ok=True)
        for name in names:
            src = os.path.join(ROOT, 'tests', 'e2e', 'fixtures', name + '.sav')
            shutil.copy(src, os.path.join(dest, name + '.sav'))
        with open(os.path.join(cache, 'SHA256SUMS'), 'w') as f:
            f.write('\n'.join(sums) + '\n')
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('command', choices=['fetch'])
    parser.add_argument('cache')
    parser.add_argument('--build')
    parser.add_argument('--saves', default=DEFAULT_SAVES)
    parser.add_argument('--print', action='store_true', dest='dry')
    a = parser.parse_args()
    if os.path.abspath(a.cache).startswith(ROOT + os.sep) and '/out/' not in os.path.abspath(a.cache) + '/':
        sys.exit('content: the cache must be outside the repository (or under out/), never where git sees it')
    return fetch(os.path.abspath(a.cache), a.build, a.saves, a.dry)


if __name__ == '__main__':
    sys.exit(main())
