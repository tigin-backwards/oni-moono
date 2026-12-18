#!/usr/bin/env -S python3 -I
"""The mod gate: a Workshop mod is installed into a run home only once onimaxxing has reviewed
the exact upload we have. Every install goes through it (ws-mods.py profile, which e2e.py's
players and mod-sweep.py use); this command checks mods without playing them.
  scripts/mod-gate.py [--build N] [--json] ID...
It prints one line per mod (pass or skip, and why) and exits 1 when any is skipped; --json
prints {id: {id, verdict, reason}} instead. A skipped mod is not played: it waits until
onimaxxing reviews its upload.

A mod passes when
  1. SteamCMD's upload handle for it (the ugchandle in appworkshop_457140.acf, a signed 64-bit
     number, taken mod 2^64; for a SteamPipe upload, which has none, its manifest), else the one
     ws-mods.py recorded for DepotDownloader's download (the manifest it fetched, in its
     ws/handles.json), is the `file` of a version in onimaxxing's mod/ID/index.json that
     has `reviewed: true`. The same upload is the same files: every one of them was analyzed,
     a standalone PLib.dll and archived_versions included;
  2. the unpacked folder (out/ws/ID) holds every DLL that version's facts (mod/ID/FILE.json)
     list in managed[], by SHA-256 (not by path: non-ASCII names come out of the zip in
     another encoding), so the unpacked copy is that upload;
  3. onimaxxing's catalog row has no malware, credentials, chatWebhook or obfuscated flag.
A mod with no binaries at all (a translation, a world) passes on 3 alone. The gate reads
onimaxxing's data as JSON and the mod's files as bytes; it never loads a mod's code.

The fallback, when onimaxxing has no data for the mod on the game build (no mod/ID/index.json:
it has not analyzed that build's uploads yet): the newest other build in REVIEWED_BUILDS whose
data passes 1 to 3 for the same upload handle. The same handle is the same files, so its review
holds on any build; the reason names the build whose review it took. A build that has data for
the mod decides alone: its "not reviewed yet" is never overruled by another build's review.

onimaxxing's data comes from https://cdn.onimaxxing.com/mods-data/BUILD/, cached in
out/modgate/cache/BUILD/ with each file's fetch time and fetched again after an hour.

Environment:
  ONI_WS          the unpacked mods (default out/ws)
  ONI_STEAMCMD    SteamCMD's folder (default out/local-tools/steamcmd)
  ONI_DEPOTDOWNLOADER  DepotDownloader's folder (default /mnt/e/oni-builds/depotdownloader)
  ONI_MODGATE     the cache (default out/modgate)
  ONI_GAME_BUILD  the game build whose onimaxxing data is read (default: the build in the game
                  folder's name, ONI_GAME_DIR or scripts/env.sh's, else U59's 744825)"""

import argparse, contextlib, hashlib, json, os, re, sys, threading, time, urllib.error, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WS = os.environ.get('ONI_WS') or os.path.join(ROOT, 'out', 'ws')
STEAMCMD = os.environ.get('ONI_STEAMCMD') or os.path.join(ROOT, 'out', 'local-tools', 'steamcmd')
ACF = os.path.join(STEAMCMD, 'dl', 'steamapps', 'workshop', 'appworkshop_457140.acf')
DEPOTDL = os.environ.get('ONI_DEPOTDOWNLOADER') or '/mnt/e/oni-builds/depotdownloader'
DEPOTDL_HANDLES = os.path.join(DEPOTDL, 'ws', 'handles.json')
OUT = os.environ.get('ONI_MODGATE') or os.path.join(ROOT, 'out', 'modgate')
CDN = 'https://cdn.onimaxxing.com/mods-data'
U59_BUILD = 744825
TTL = 3600
FLAGS = ('malware', 'credentials', 'chatWebhook', 'obfuscated')
# Local builds, not on the Workshop, that do not run on this game update: {id: why}. Specs that
# install them are skipped with that reason. Fast Track's GitHub builds pass on master (U59).
NOT_ON_THIS_UPDATE = {'9000000001': 'Fast Track does not run on U60 (its GitHub builds pass on U59 only)'}
# The user's exceptions for mods a spec needs before onimaxxing has analyzed their upload: {id:
# (upload handle, {relative path: SHA-256} of every binary, why)}. Such a mod passes only when
# SteamCMD's handle is that upload and the unpacked binaries are exactly these files (none more,
# none differing), and onimaxxing flags nothing. Each was read before it was pinned.
USER_EXCEPTIONS = {
    '3408518726': (
        '15844966683619590494',
        {'LoadingPip.dll': '62ab2d565dac5e8425d7e166acde5d3885ede76f1e67414e5cd3e1ea41c3a471'},
        "the user's exception for loading-animation-pip-d3d11, 2026-11-24 (Loading Pip 1.4.0)",
    ),
    '3802090892': (
        '13679339843057888814',
        {'PipLicksButt.dll': '5097a9efba2a237a72a5e8bc39a814e94acd4001266d4a3bc8fc67f37859e493'},
        "the user's exception for loading-animation-pip-d3d11, 2026-11-24 (Pip Licks Butt 1.0.0.0)",
    ),
    '2837919908': (
        '17881367367258103999',
        {
            'Rocketry Expanded.dll': 'c88546b8037bbe865a123ced94730a1dfda72576c70ba72c10d2d7a72675fd2a',
            'archived_versions/U59/Rocketry Expanded.dll': '51f436c97c75eeada3af8f3de8ed3ab52b2f3d3b853a02945fdc9b9397cea147',
        },
        "the user's exception for #191, 2026-12-07 (Rocketry Expanded, trusted by the user)",
    ),
}
# The builds onimaxxing publishes data for, newest first: the fallback's order (see above).
REVIEWED_BUILDS = (766087, 764961, 764025, 763796, 763023, 761654, 761211, 761015, 744825)
BINARY_EXT = ('.dll', '.exe', '.so', '.dylib')
BINARY_MAGIC = (b'\x7fELF', b'\xfe\xed\xfa\xce', b'\xfe\xed\xfa\xcf', b'\xce\xfa\xed\xfe', b'\xcf\xfa\xed\xfe')


def game_build():
    if os.environ.get('ONI_GAME_BUILD'):
        return int(os.environ['ONI_GAME_BUILD'])
    game = os.environ.get('ONI_GAME_DIR') or ''
    if not game:
        with open(os.path.join(ROOT, 'scripts', 'env.sh'), encoding='utf-8') as f:
            m = re.search(r'^game="\$\{ONI_GAME_DIR:-([^}]*)\}"', f.read(), re.M)
        game = m.group(1) if m else ''
    m = re.search(r'-(\d{6,})/?$', game)
    return int(m.group(1)) if m else U59_BUILD


def http_get(url):
    """URL's bytes, or None on a 404. The CDN refuses Python's default user agent."""
    last = None
    for attempt in range(3):
        try:
            request = urllib.request.Request(url, headers={'User-Agent': 'moono-mod-gate/1'})
            with urllib.request.urlopen(request, timeout=30) as r:
                return r.read()
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
            last = e
        except (urllib.error.URLError, TimeoutError, ConnectionError) as e:
            last = e
        time.sleep(attempt + 1)
    raise ConnectionError(f'{url}: {last}')


def replace(path, data):
    """PATH holds DATA, written whole: other gates (a sweep's two players install at once) read
    the cache meanwhile and may write the same file, so each writes a temporary file of its own."""
    tmp = f'{path}.{os.getpid()}.{threading.get_ident()}.tmp'
    with open(tmp, 'wb') as f:
        f.write(data)
    os.replace(tmp, path)


class Onimaxxing:
    """onimaxxing's published data for one build, cached in CACHE (out/modgate/cache/BUILD) with
    the time each file was fetched. What comes back is data, parsed as JSON and nothing else."""

    def __init__(self, build, cache=None, fetch=http_get):
        self.build, self.fetch = build, fetch
        self.cache = cache or os.path.join(OUT, 'cache', str(build))
        self.rows = None

    def get(self, rel):
        """The JSON at REL under the build's data, or None when onimaxxing has none. A copy younger
        than TTL is used; one that cannot be fetched again is used however old."""
        if not re.fullmatch(r'catalog\.json|mod/\d+/(index|\d+)\.json', rel):
            raise ValueError(f'not an onimaxxing data path: {rel}')
        path = os.path.join(self.cache, rel)
        meta = None
        if os.path.exists(path + '.meta'):
            with open(path + '.meta', encoding='utf-8') as f:
                meta = json.load(f)
        if not meta or time.time() - meta['fetchedAt'] >= TTL:
            try:
                data = self.fetch(f'{CDN}/{self.build}/{rel}')
                if data is not None:
                    json.loads(data)
            except (ConnectionError, ValueError, OSError):
                if not meta:
                    raise
            else:
                os.makedirs(os.path.dirname(path), exist_ok=True)
                if data is not None:
                    replace(path, data)
                else:
                    with contextlib.suppress(FileNotFoundError):
                        os.remove(path)
                meta = {'url': f'{CDN}/{self.build}/{rel}', 'fetchedAt': int(time.time()), 'found': data is not None}
                replace(path + '.meta', json.dumps(meta).encode())
        if not meta.get('found') or not os.path.exists(path):
            return None
        with open(path, encoding='utf-8') as f:
            return json.load(f)

    def other(self, build):
        """The same reader for another build, its cache beside this one's."""
        return Onimaxxing(build, os.path.join(os.path.dirname(self.cache.rstrip(os.sep)), str(build)), self.fetch)

    def row(self, mid):
        """The catalog's row for MID ({column: value}), or None."""
        if self.rows is None:
            data = self.get('catalog.json') or {}
            cols = data.get('cols') if isinstance(data, dict) else None
            self.rows = {}
            if isinstance(cols, dict) and isinstance(cols.get('id'), list):
                names = [k for k, v in cols.items() if isinstance(v, list) and len(v) == len(cols['id'])]
                for i, row_id in enumerate(cols['id']):
                    self.rows[str(row_id)] = {k: cols[k][i] for k in names}
        return self.rows.get(mid)


def upload_handles(acf=ACF, depot=DEPOTDL_HANDLES):
    """{id: upload handle (unsigned, as a string)}: SteamCMD's from appworkshop_457140.acf (the
    ugchandle, else for a SteamPipe upload the manifest), else DepotDownloader's manifest as
    ws-mods.py recorded it."""
    handles = {}
    if os.path.exists(depot):
        with open(depot, encoding='utf-8') as f:
            data = json.load(f)
        handles.update({str(k): str(v) for k, v in data.items() if re.fullmatch(r'\d+', str(v))} if isinstance(data, dict) else {})
    if not os.path.exists(acf):
        return handles
    with open(acf, encoding='utf-8', errors='replace') as f:
        text = f.read()
    steam = {}
    for mid, body in re.findall(r'"(\d+)"\s*\{([^{}]*)\}', text):
        # A SteamPipe upload has no ugchandle; its manifest is the upload's id, which
        # onimaxxing keys its versions and facts by in the same way.
        value = re.search(r'"ugchandle"\s*"(-?\d+)"', body) or re.search(r'"manifest"\s*"(-?\d+)"', body)
        if value and value.group(1) not in ('0', '-1'):
            steam.setdefault(mid, str(int(value.group(1)) % (1 << 64)))
    return handles | steam


def binaries(folder):
    """{relative path: sha256} of the folder's binaries: DLLs, executables and libraries, by
    their name or their first bytes (MZ, ELF, Mach-O)."""
    found = {}
    for base, _, names in os.walk(folder):
        for name in names:
            path = os.path.join(base, name)
            if os.path.islink(path) or not os.path.isfile(path):
                continue
            with open(path, 'rb') as f:
                data = f.read()
            if name.lower().endswith(BINARY_EXT) or data[:2] == b'MZ' or data[:4] in BINARY_MAGIC:
                found[os.path.relpath(path, folder)] = hashlib.sha256(data).hexdigest()
    return found


def check(mid, oni, handles, ws=WS, builds=REVIEWED_BUILDS):
    """{id, verdict ('pass' or 'skip'), reason} for the unpacked mod MID."""

    def verdict(ok, reason):
        return {'id': mid, 'verdict': 'pass' if ok else 'skip', 'reason': reason}

    if mid in NOT_ON_THIS_UPDATE:
        return verdict(False, NOT_ON_THIS_UPDATE[mid])
    folder = os.path.join(ws, mid)
    if not os.path.isdir(folder) or not os.listdir(folder):
        return verdict(False, 'not downloaded')  # an empty folder is what a failed unpack left
    flags = flagged(oni, mid)
    if flags:
        return verdict(False, 'onimaxxing flags it: ' + ', '.join(flags))
    have = binaries(folder)
    if not have:
        return verdict(True, 'no binaries')
    handle = handles.get(mid)
    if not handle:
        return verdict(False, 'SteamCMD and DepotDownloader record no upload handle for it')
    if mid in USER_EXCEPTIONS:
        pinned_handle, pinned, why = USER_EXCEPTIONS[mid]
        if handle != pinned_handle:
            return verdict(False, f'{why}: pinned to upload {pinned_handle}, SteamCMD has {handle}')
        if have != pinned:
            return verdict(False, f'{why}: the unpacked binaries are not the pinned ones')
        return verdict(True, f'{why}: upload {handle}, binaries as pinned')
    ok, reason = review(oni, mid, handle, have)
    if ok is not None:
        return verdict(ok, reason)
    # No data for the mod on this build: the newest other build that reviewed this upload.
    for build in builds:
        if build == oni.build:
            continue
        other = oni.other(build)
        try:
            flags = flagged(other, mid)
            ok, why = review(other, mid, handle, have)
        except (ConnectionError, ValueError, OSError):
            continue
        if ok and not flags:
            return verdict(True, f'{why}, on build {build} (onimaxxing has no data for it on {oni.build})')
    return verdict(False, f'not reviewed by onimaxxing yet: no data for it on {oni.build}, and no other build reviewed upload {handle}')


def flagged(oni, mid):
    """The flags onimaxxing's catalog row for MID raises on ONI's build."""
    analysis = (oni.row(mid) or {}).get('analysis') or {}
    return [k for k in FLAGS if analysis.get(k)]


def review(oni, mid, handle, have):
    """(True, why) when ONI's build reviewed upload HANDLE and the binaries HAVE are its files,
    (False, why) when it did not, (None, None) when it has no data for the mod at all."""
    index = oni.get(f'mod/{mid}/index.json')
    if index is None:
        return None, None
    versions = [v for v in index.get('versions') or [] if isinstance(v, dict)]
    version = next((v for v in versions if str(v.get('file')) == handle), None)
    if not version:
        return False, f'not reviewed by onimaxxing yet: upload {handle} is not analyzed (its current upload is {index.get("current")})'
    if version.get('reviewed') is not True:
        return False, f'not reviewed by onimaxxing yet: upload {handle} (version {version.get("version")}) is analyzed, not reviewed'
    facts = oni.get(f'mod/{mid}/{handle}.json') or {}
    if str(facts.get('hcontentFile')) != handle:
        return False, f'onimaxxing has no facts for upload {handle}'
    hashes = set(have.values())
    differ = [str(m.get('path')) for m in facts.get('managed') or [] if isinstance(m, dict) and m.get('sha256') and m['sha256'] not in hashes]
    if differ:
        return False, f'the unpacked copy is not upload {handle}: ' + ', '.join(differ) + ' differ'
    return True, f'onimaxxing reviewed upload {handle} (version {version.get("version")})'


def gate(ids, build=None, ws=WS, acf=ACF, oni=None, builds=REVIEWED_BUILDS, depot=DEPOTDL_HANDLES):
    """{id: verdict} for the unpacked mods IDS (see check)."""
    oni = oni or Onimaxxing(build or game_build())
    handles = upload_handles(acf, depot)
    results = {}
    for mid in ids:
        if not re.fullmatch(r'\d+', mid):
            results[mid] = {'id': mid, 'verdict': 'skip', 'reason': 'not a Workshop id'}
            continue
        try:
            results[mid] = check(mid, oni, handles, ws, builds)
        except (ConnectionError, ValueError, OSError) as e:
            results[mid] = {'id': mid, 'verdict': 'skip', 'reason': f'onimaxxing\'s data could not be read: {e}'}
    return results


def main(argv):
    p = argparse.ArgumentParser(description='Check Workshop mods with the mod gate, without playing them.')
    p.add_argument('ids', nargs='+')
    p.add_argument('--build', type=int)
    p.add_argument('--json', action='store_true')
    opts = p.parse_args(argv)
    results = gate(list(dict.fromkeys(opts.ids)), opts.build)
    if opts.json:
        print(json.dumps(results))
    else:
        for r in results.values():
            print(f'{r["verdict"]}\t{r["id"]}\t{r["reason"]}')
    return 1 if any(r['verdict'] != 'pass' for r in results.values()) else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
