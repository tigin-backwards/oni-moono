"""SDBM hashes back to names: the game keys elements, tags and prefabs by Hash.SDBMLower(name), a
signed 32-bit number, and logs and dumps show the number. The names come from the game's own
files (its elements' YAML and the identifiers and strings in its managed assemblies), indexed
once per game folder and cached under out/moono-cache/sdbm/."""

import glob, json, os, re

IDENT = re.compile(rb'[A-Za-z_][A-Za-z0-9_]{2,60}')
IDENT_TEXT = re.compile(r'[A-Za-z_][A-Za-z0-9_]{2,60}')


def sdbm_lower(name):
    """Hash.SDBMLower: the SDBM hash of NAME lowered, as the game's signed int."""
    v = 0
    for c in name.lower():
        v = (ord(c) + (v << 6) + (v << 16) - v) & 0xFFFFFFFF
    return v - (1 << 32) if v >= 1 << 31 else v


def names_in_bytes(data):
    """Identifier-like names in DATA: ASCII runs (metadata, YAML) and UTF-16 runs (a .NET
    assembly's user strings)."""
    found = {m.decode('ascii') for m in IDENT.findall(data)}
    # UTF-16 at either byte parity (a user string's place in its heap is not aligned).
    for parity in (0, 1):
        chunk = data[parity:]
        found.update(IDENT_TEXT.findall(chunk[: len(chunk) & ~1].decode('utf-16-le', 'replace')))
    return found


def game_sources(game):
    """The files of the game folder GAME whose names are worth hashing."""
    data = next((d for d in glob.glob(os.path.join(game, '*_Data')) if os.path.isdir(d)), None)
    if not data:
        return []
    files = []
    managed = os.path.join(data, 'Managed')
    for name in ('Assembly-CSharp.dll', 'Assembly-CSharp-firstpass.dll'):
        if os.path.exists(os.path.join(managed, name)):
            files.append(os.path.join(managed, name))
    files += sorted(glob.glob(os.path.join(data, 'StreamingAssets', '**', 'elements', '*.yaml'), recursive=True))
    return files


def build_index(sources, extra_names=()):
    """{hash: [names]} over the names in SOURCES (paths) and EXTRA_NAMES."""
    names = set(extra_names)
    for path in sources:
        with open(path, 'rb') as f:
            names |= names_in_bytes(f.read())
    index = {}
    for n in names:
        index.setdefault(sdbm_lower(n), set()).add(n)
    return {h: sorted(v) for h, v in index.items()}


def cached_index(game, cache_dir):
    """The index of the game folder GAME, built once into CACHE_DIR (keyed by the folder's name
    and its Assembly-CSharp.dll's size); {} when GAME has no data."""
    sources = game_sources(game)
    if not sources:
        return {}
    key = re.sub(r'[^\w.-]', '_', os.path.basename(os.path.normpath(game))) + f'-{os.path.getsize(sources[0])}'
    path = os.path.join(cache_dir, key + '.json')
    if os.path.exists(path):
        with open(path, encoding='utf-8') as f:
            return {int(k): v for k, v in json.load(f).items()}
    index = build_index(sources)
    os.makedirs(cache_dir, exist_ok=True)
    with open(path + '.tmp', 'w', encoding='utf-8') as f:
        json.dump({str(k): v for k, v in index.items()}, f)
    os.replace(path + '.tmp', path)
    return index


def candidate_numbers(text):
    """Integers in TEXT that may be SDBM hashes: signed 32-bit, at least six digits (smaller
    numbers are counts and cells far more often than hashes)."""
    found = []
    for m in re.finditer(r'(?<![\w.+])(-?\d{6,10})(?![\w.])', text):
        n = int(m.group(1))
        if -(1 << 31) <= n < (1 << 31) and n not in found:
            found.append(n)
    return found


def lookup(numbers, index):
    """{number: [names]} for the NUMBERS the index knows, one spelling per name (the mixed-case
    one when there is one: Water over WATER and water)."""
    found = {}
    for n in numbers:
        if n not in index:
            continue
        by_lower = {}
        for name in index[n]:
            best = by_lower.get(name.lower())
            if best is None or (best in (best.upper(), best.lower()) and name not in (name.upper(), name.lower())):
                by_lower[name.lower()] = name
        found[n] = sorted(by_lower.values())
    return found
