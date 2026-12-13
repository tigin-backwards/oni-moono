#!/usr/bin/env python3
"""Asteroid maps: every world of every shipped cluster, generated from one seed and captured whole
in our player, as the ONI wiki's map images are (the whole asteroid, no fog of war, no UI, right
after worldgen).

    seed-maps.py list [--game DIR]
    seed-maps.py specs [--seed N] [--out DIR] [--raw DIR] [--game-raw DIR] [--screen WxH] [--game DIR] [CLUSTER...]
    seed-maps.py finish [--raw DIR] [--out DIR] [--max-bytes N] [--max-mp N] [--jobs N] [--build NAME] [--seed N] [--notes FILE]

`list` prints the game's clusters (its worldgen/clusters, the DLC folders' included; the editor-only
ones left out): coordinate prefix, id, category, Spaced Out or not, and the worlds with their sizes.

`specs` writes an e2e spec a cluster (CLUSTER: coordinate prefixes; default all) into --out
(default out/maps/specs). Each starts a new game from PREFIX-SEED-0-0-0 (default settings, no
story traits, no DLC mixing) through the menus, embarks, and captures every world while the
welcome message still pauses the game (cycle 1, nothing built) with E2eDriver's map.capture (the
worldgen spawns placed, the fog of war off, the game's screenshot mode; the window shaped like the
world and the camera framing it exactly, captured super-sized): RAW/PREFIX/wN.png and its .json
(the world's id, name, file, size and the pixels a cell). Run them in batches of jobs under 15
minutes, on Windows (Direct3D 11 drew the wiki's maps best: the sky's planet, as the original's
default renderer; --game-raw is RAW as Windows sees it):

    seed-maps.py specs --raw /mnt/c/.../raw --game-raw 'C:\\...\\raw'
    WIN_RENDERER=d3d11 WIN_STEAM_STUB=out/local-tools/steamstub-dlc-win/steam_api64.dll \\
        scripts/e2e-windows/run.py --player ours out/maps/specs/CER-A.yaml ...

or on Linux with scripts/e2e.py (OpenGL, for trying things out).

`finish` writes each capture at full size in the best form the wiki takes and displays: lossless
WebP where it fits the upload limit (--max-bytes) and the thumbnail limit for non-JPEG images
(--max-mp), else JPEG at the highest quality from 95 that fits. Worlds the wiki has a map image of
get that file's name (its extension changed where the format did; index.md's "Renamed" table lists
those), in --out; every other world goes to OUT/new/ as "<Asteroid> Map", with "<Cluster> - " in
front where the asteroid repeats. OUT/index.md lists them all.

Not part of the product: a tool for the wiki's images, at the build in out/local-tools/qa.env."""

import argparse
import glob
import json
import os
import re
import shutil
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# The cluster category selection screen's toggle for each ClusterLayout.ClusterCategory.
CATEGORY_TOGGLE = {
    'Vanilla': 'VanillaStyleGame',
    'SpacedOutVanillaStyle': 'ClassicStyleGame',
    'SpacedOutStyle': 'SpacedOutGame',
    'Special': 'EventGame',
}

# The wiki's asteroid map files (oxygennotincluded.wiki.gg, the asteroid pages' map images as of
# 2026-12), by the cluster and world that make them. A world in several clusters (the moonlets)
# is the wiki's from one of them; the rest go to new/.
WIKI = {
    # Base game (no Spaced Out).
    ('SNDST-A', 'SandstoneDefault'): ['Terra Map.png'],
    ('FRST-A', 'ForestDefault'): ['Arboria Map.png'],
    ('HTFST-A', 'ForestHot'): ['Aridio Map.png'],
    ('LUSH-A', 'ForestLush'): ['Verdante map.png'],
    ('BAD-A', 'Badlands'): ['Badlands Map.png'],
    ('OASIS-A', 'Oasis'): ['Oasisse Map.png'],
    ('OCAN-A', 'Oceania'): ['Oceania Map.png'],
    ('S-FRZ', 'SandstoneFrozen'): ['Rime Map.png'],
    ('VOLCA', 'Volcanic'): ['Volcanea Map.png'],
    ('CER-A', 'CeresBaseGameAsteroid'): ['Ceres Asteroid Map.jpg'],
    ('CERS-A', 'CeresBaseGameShatteredAsteroid'): ['Blasted Ceres Asteroid Map.jpg'],
    ('PRE-A', 'PrehistoricBaseGameAsteroid'): ['Relica Asteroid Map.jpg'],
    ('PRES-A', 'PrehistoricShatteredBaseGameAsteroid'): ['RelicAAAAAAAGHH Asteroid Map.jpg'],
    ('AQU-A', 'AquaticBaseGameAsteroid'): ['Marinea Asteroid Map.jpg'],
    # Spaced Out, classic style.
    ('V-SNDST-C', 'VanillaSandstoneDefault'): ['Terra Asteroid (Spaced Out) Map.jpg', 'Terra Map (Spaced Out).jpg'],
    ('V-FRST-C', 'VanillaArboria'): ['Arboria Asteroid (Spaced Out) Map.jpg'],
    ('V-HTFST-C', 'VanillaAridio'): ['Aridio Asteroid (Spaced Out) Map.jpg'],
    ('V-BAD-C', 'VanillaBadlands'): ['The Badlands Asteroid (Spaced Out) Map.jpg'],
    ('V-LUSH-C', 'VanillaForestDefault'): ['Verdante Asteroid (Spaced Out) Map.jpg'],
    ('V-OASIS-C', 'VanillaOasis'): ['Oasisse Asteroid (Spaced Out) Map.jpg'],
    ('V-OCAN-C', 'VanillaOceania'): ['Oceania Asteroid (Spaced Out) Map.jpg'],
    ('V-SFRZ-C', 'VanillaSandstoneFrozen'): ['Rime Asteroid (Spaced Out) Map.jpg'],
    ('V-SWMP-C', 'VanillaSwampDefault'): ['Squelchy Asteroid Map.jpg'],
    ('V-VOLCA-C', 'VanillaVolcanic'): ['Volcanea Asteroid (Spaced Out) Map.jpg'],
    ('V-CER-C', 'CeresClassicAsteroid'): ['Ceres Asteroid (Spaced Out) Map.jpg'],
    ('V-CERS-C', 'CeresClassicShatteredAsteroid'): ['Blasted Ceres Asteroid (Spaced Out) Map.jpg'],
    ('V-PRE-C', 'PrehistoricClassicAsteroid'): ['Relica Asteroid (Spaced Out) Map.jpg'],
    ('V-PRES-C', 'PrehistoricShatteredClassicAsteroid'): ['RelicAAAAAAAGHH Asteroid (Spaced Out) Map.jpg'],
    ('KF23-C', 'StrangeAsteroidKleiFest2023Cluster'): ['Skewed Asteroid (Spaced Out) Map.jpg'],
    ('V-SNDST-C', 'MediumRadioactiveVanillaWarpPlanet'): ['Radioactive Swamp Asteroid Map.jpg'],
    ('V-FRST-C', 'MediumSandyRadioactiveVanillaWarpPlanet'): ['Radioactive Terra Asteroid Map.jpg'],
    ('V-HTFST-C', 'MediumSandySwamp'): ['Radioactive Terrabog Asteroid Map.jpg'],
    ('V-SFRZ-C', 'MediumSwampy'): ['Stinko Swamp Asteroid Map.jpg'],
    ('V-OCAN-C', 'MediumForestyWasteland'): ['Glowood Wasteland Asteroid Map.jpg'],
    ('V-SWMP-C', 'MediumForestyRadioactiveVanillaWarpPlanet'): ['Radioactive Forest Asteroid Map.jpg'],
    ('V-SNDST-C', 'TundraMoonlet'): ['Tundra Asteroid Map.jpg'],
    ('V-SNDST-C', 'MarshyMoonlet'): ['Marshy Asteroid Map.png'],
    ('V-SNDST-C', 'MooMoonlet'): ['Moo Asteroid Map.jpg'],
    ('V-SNDST-C', 'WaterMoonlet'): ['Water Asteroid Map.jpg'],
    ('V-SNDST-C', 'NiobiumMoonlet'): ['Superconductive Asteroid Map.jpg'],
    ('V-SNDST-C', 'MiniRegolithMoonlet'): ['Regolith Asteroid Map.jpg'],
    # Spaced Out style.
    ('SNDST-C', 'RegolithMoonlet'): ['Regolith Asteroid Map (var2).jpg'],
    ('SNDST-C', 'TerraMoonlet'): ['Terrania Asteroid Map.jpg', 'Sandstone Asteroid Map Layout.jpg'],
    ('SNDST-C', 'IdealLandingSite'): ['Irradiated Forest Asteroid Map.jpg'],
    ('SNDST-C', 'WarpOilySwamp'): ['Oily Swamp Asteroid Map.jpg'],
    ('FRST-C', 'ForestMoonlet'): ['Folia Asteroid Map.jpg', 'Forest Moonlet Map Layout.jpg'],
    ('FRST-C', 'SwampyLandingSite'): ['Irradiated Swampy Asteroid Map.jpg'],
    ('FRST-C', 'OilRichWarpTarget'): ['Rusty Oil Asteroid Map.jpg'],
    ('SWMP-C', 'SwampMoonlet'): ['Quagmiris Asteroid Map.jpg', 'Swampy Asteroid Map Layout.jpg'],
    ('SWMP-C', 'MetalHeavyLandingSite'): ['Irradiated Marsh Asteroid Map.jpg'],
    ('CER-C', 'CeresSpacedOutAsteroid'): ['Ceres Minor Asteroid Map.jpg'],
    ('M-CERS-C', 'MiniShatteredStartAsteroid'): ['Ceres Mantle Asteroid Map.png'],
    ('M-CERS-C', 'MiniShatteredGeoAsteroid'): ['Ceres Core Asteroid Map.png'],
    ('PRE-C', 'PrehistoricSpacedOutAsteroid'): ['Relica Minor Asteroid Map.jpg'],
    ('PRE-C', 'WarpOilySandySwamp'): ['Oily Sandy Swamp Asteroid Map.jpg'],
    ('M-BAD-C', 'MiniBadlandsStart'): ['The Desolands Asteroid Map.jpg'],
    ('M-FLIP-C', 'MiniFlippedStart'): ['Flipped Asteroid Map.jpg'],
    ('M-FRZ-C', 'MiniForestFrozenStart'): ['Frozen Forest Asteroid Map.jpg'],
    ('M-SWMP-C', 'MiniMetallicSwampyStart'): ['Metallic Swampy Asteroid Map.jpg'],
    ('M-RAD-C', 'MiniRadioactiveOceanStart'): ['Radioactive Ocean Asteroid Map.jpg'],
}

# Names for new/ where the game's own name is not the wiki's (its pages add "Asteroid" and mark the
# Spaced Out versions of the base game's asteroids).
NEW_NAMES = {
    ('KF23-A', 'StrangeAsteroidKleiFest2023'): 'Skewed Asteroid',
    ('V-AQU-C', 'AquaticClassicAsteroid'): 'Marinea Asteroid (Spaced Out)',
    ('AQU-C', 'AquaticSpacedOutAsteroid'): 'Marinea Minor Asteroid',
}

# The wiki's map files no capture here stands for, and why.
NOT_MADE = {
    'Ceres Fragment Asteroid Map (Marshy).jpg': 'a DLC-mixing asteroid (Ceres Fragment in place of a moonlet), from other seeds; the maps here are made without mixing',
    'Ceres Fragment Asteroid Map (Moo).jpg': 'as above',
    'Ceres Fragment Asteroid Map (Tundra).jpg': 'as above',
    'Ceres Fragment Asteroid Map (Water).jpg': 'as above',
    'Relica Fragment Asteroid Map (Marshy).jpg': 'a DLC-mixing asteroid (Relica Fragment in place of a moonlet); the maps here are made without mixing',
    'Relica Fragment Asteroid Map (Moo).jpg': 'as above',
    'Relica Fragment Asteroid Map (Regolith).jpg': 'as above',
    'Relica Fragment Asteroid Map (Tundra).jpg': 'as above',
    'Relica Fragment Asteroid Map (Water).jpg': 'as above',
    'Demolior Impactor Map.jpg': 'the Demolior impactor, not a generated world',
}


def game_dir(given):
    if given:
        return given
    if os.environ.get('QA_U57_GAME'):
        return os.environ['QA_U57_GAME']
    env = os.path.join(ROOT, 'out', 'local-tools', 'qa.env')
    if os.path.exists(env):
        out = subprocess.run(['bash', '-c', f'root={ROOT!r}; source {env!r}; echo "$QA_U57_GAME"'], capture_output=True, text=True).stdout.strip()
        if out:
            return out
    sys.exit('seed-maps: no game folder (--game, QA_U57_GAME or out/local-tools/qa.env)')


def strings(assets):
    """English names by STRINGS key, from the game's strings template."""
    names, key = {}, None
    with open(os.path.join(assets, 'strings', 'strings_template.pot'), encoding='utf-8') as f:
        for line in f:
            if line.startswith('msgctxt "'):
                key = line[9:].rstrip().rstrip('"')
            elif line.startswith('msgid "') and key:
                names[key] = re.sub(r'<[^>]+>', '', line[7:].rstrip().rstrip('"'))
                key = None
    return names


def clusters(game):
    """The game's clusters (not the editor-only ones), each a dict."""
    import yaml

    assets = glob.glob(os.path.join(game, '*_Data', 'StreamingAssets'))[0]
    names = strings(assets)
    sources = [('', os.path.join(assets, 'worldgen'))] + [
        (os.path.basename(d) + '::', os.path.join(d, 'worldgen')) for d in sorted(glob.glob(os.path.join(assets, 'dlc', '*')))
    ]
    worlds = {}
    for prefix, folder in sources:
        for path in glob.glob(os.path.join(folder, 'worlds', '*.yaml')):
            with open(path) as f:
                y = yaml.safe_load(f)
            size = y.get('worldsize') or {}
            worlds[prefix + 'worlds/' + os.path.basename(path)[:-5]] = {
                'size': (size.get('X'), size.get('Y')),
                'name': names.get(str(y.get('name', '')), y.get('name')),
            }
    result = []
    for prefix, folder in sources:
        for path in sorted(glob.glob(os.path.join(folder, 'clusters', '*.yaml'))):
            with open(path) as f:
                y = yaml.safe_load(f)
            if y.get('skip'):
                continue
            category = y.get('clusterCategory')
            if category not in CATEGORY_TOGGLE:
                continue
            placements = [w['world'] for w in y.get('worldPlacements', [])]
            result.append(
                {
                    'id': prefix + 'clusters/' + os.path.basename(path)[:-5],
                    'prefix': y['coordinatePrefix'],
                    'name': names.get(str(y.get('name', '')), y.get('name')),
                    'category': category,
                    'spaced_out': 'EXPANSION1_ID' in (y.get('requiredDlcIds') or []),
                    # A cluster with a fixed coordinate (The Lab's) takes that seed whatever is typed.
                    'fixed_seed': y.get('fixedCoordinate'),
                    'worlds': [dict(file=w, **worlds.get(w, {'size': (None, None), 'name': w})) for w in placements],
                }
            )
    return result


def spec(cluster, seed, raw, screen):
    if cluster['fixed_seed'] is not None:
        seed = cluster['fixed_seed']
    coordinate = f'{cluster["prefix"]}-{seed}-0-0-0'
    toggle = CATEGORY_TOGGLE[cluster['category']]
    lines = [
        f'# {cluster["name"]} ({cluster["id"]}) from {coordinate}: every world captured by map.capture',
        '# (scripts/seed-maps.py).',
        'from: main-menu',
    ]
    if not cluster['spaced_out']:
        lines.append('spaced_out: false')
    lines += ['memory_gb: 10', 'steps:']
    if cluster['spaced_out']:
        lines += [
            '  - ui_wait: {path: "**/VideoScreen/CloseButton", cond: stable, frames: 3000}',
            '  - click: {ui: "**/VideoScreen/CloseButton"}',
            '  - ui_wait: {path: "**/VideoScreen", cond: gone, frames: 600}',
            '  - ui_wait: {path: "**/MainMenuButtons", cond: stable, frames: 3000}',
        ]
    else:
        lines.append('  - ui_wait: {path: "**/MainMenu/**/MainMenuButtons", cond: stable, frames: 3000}')
    lines += [
        '  - click: {text: "NEW GAME", under: "**/MainMenuButtons"}',
        '  - ui_wait: {path: "**/ModeSelectScreen/Panel/Content/RootToggles/StandardGame", cond: stable}',
        '  - click: {ui: "**/ModeSelectScreen/Panel/Content/RootToggles/StandardGame"}',
        f'  - ui_wait: {{path: "**/ClusterCategorySelectionScreen/Panel/Content/RootToggles/{toggle}", cond: stable}}',
        f'  - click: {{ui: "**/ClusterCategorySelectionScreen/Panel/Content/RootToggles/{toggle}"}}',
        '  - ui_wait: {path: "**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton", cond: stable, frames: 3000}',
        '  - click: {ui: "**/CoordinateContainer/SeedInput"}',
        '  - ui_wait: {path: "**/CoordinateContainer/SeedInput", cond: stable}',
        f'  - type: {{ui: "**/CoordinateContainer/SeedInput", text: "{coordinate}", clear: true, enter: true}}',
        f'  - ui_wait: {{path: "**/CoordinateContainer/SeedInput/Text Area/Text", cond: text, value: "~{coordinate}"}}',
        '  - expect_state:',
        f'      "CustomGameSettings.Instance.GetCurrentQualitySetting(\\"ClusterLayout\\").id": {cluster["id"]}',
        f'      "CustomGameSettings.Instance.GetSettingsCoordinate()": {coordinate}',
        '  - click: {ui: "**/ColonyDestinationScreen2/Layout/Buttons/LaunchButton"}',
        '  - ui_wait: {path: "**/MinionSelectScreen/Content/BottomContent/Buttons/ProceedButton", cond: stable, frames: 60000}',
        '  - click: {ui: "**/MinionSelectScreen/Content/BottomContent/Buttons/ProceedButton"}',
        '  - ui_wait: {path: "**/MinionSelectScreen", cond: gone, frames: 6000}',
        # The welcome message pauses the game until its Begin button: the world as generated.
        '  - ui_wait: {path: "**/WattsonMessage/Dialog/FG/Button", cond: interactable, frames: 3000}',
        f'  - expect_state: {{"ClusterManager.Instance.WorldContainers.Count": {len(cluster["worlds"])}}}',
    ]
    width, height = screen
    sep = '\\' if re.match(r'^[A-Za-z]:\\', raw) else '/'
    for i in range(len(cluster['worlds'])):
        path = sep.join([raw.rstrip(sep), cluster['prefix'], f'w{i}.png'])
        lines.append(f"  - driver: {{map.capture: {{world: {i}, long: 9300, max_cell: 54, path: '{path}', screen: [{width}, {height}], timeout: 900}}}}")
    return '\n'.join(lines) + '\n'


def cmd_list(args):
    for c in clusters(game_dir(args.game)):
        worlds = ', '.join(f'{w["file"].split("/")[-1]} {w["size"][0]}x{w["size"][1]}' for w in c['worlds'])
        print(f'{c["prefix"]:10} {c["id"]:48} {c["category"]:22} {"SO" if c["spaced_out"] else "base"}  {c["name"]}: {worlds}')


def cmd_specs(args):
    os.makedirs(args.out, exist_ok=True)
    chosen = [c for c in clusters(game_dir(args.game)) if not args.clusters or c['prefix'] in args.clusters]
    for c in chosen:
        os.makedirs(os.path.join(args.raw, c['prefix']), exist_ok=True)
        path = os.path.join(args.out, c['prefix'] + '.yaml')
        with open(path, 'w') as f:
            f.write(spec(c, args.seed, args.game_raw or os.path.abspath(args.raw), [int(v) for v in args.screen.split('x')]))
        print(path)


def encode(png, stem, max_bytes, max_mp):
    """The capture PNG as STEM + .webp or .jpg, the best the wiki takes and displays: lossless
    WebP where it fits under MAX_BYTES (the upload limit) and the image under MAX_MP megapixels
    (the largest PNG or WebP the wiki thumbnails; JPEGs of any size get thumbnails), else a JPEG
    at the highest quality from 95 down that fits, 4:4:4. Never scaled. Returns (path, format)."""
    from PIL import Image

    Image.MAX_IMAGE_PIXELS = None
    image = Image.open(png).convert('RGB')
    # Lossless WebP comes out at about 0.8 of the capture's PNG.
    if image.width * image.height <= max_mp * 1e6 and os.path.getsize(png) * 0.7 <= max_bytes:
        path = stem + '.webp'
        image.save(path, lossless=True, quality=100, method=6)
        if os.path.getsize(path) <= max_bytes:
            return path, 'WebP lossless'
        os.remove(path)
    path = stem + '.jpg'

    def fits(quality):
        image.save(path, quality=quality, subsampling=0, optimize=True)
        return os.path.getsize(path) <= max_bytes

    best = None
    if fits(95):
        best = 95
    else:
        # The highest quality that fits: binary search over 60..94.
        low, high = 60, 94
        while low <= high:
            quality = (low + high) // 2
            if fits(quality):
                best, low = quality, quality + 1
            else:
                high = quality - 1
        if best is None:
            raise SystemExit(f'{png}: no JPEG quality from 60 fits in {max_bytes} bytes')
        fits(best)
    return path, f'JPEG {best}'


def finish_one(job):
    png, stems, max_bytes, max_mp = job
    path, kind = encode(png, os.path.splitext(stems[0])[0], max_bytes, max_mp)
    ext = os.path.splitext(path)[1]
    paths = [path]
    for stem in stems[1:]:
        paths.append(os.path.splitext(stem)[0] + ext)
        shutil.copyfile(path, paths[-1])
    print(', '.join(os.path.basename(p) for p in paths), kind, flush=True)
    return paths, kind


def cmd_finish(args):
    import multiprocessing

    shots = []
    for meta in sorted(glob.glob(os.path.join(args.raw, '*', 'w*.png.json'))):
        with open(meta) as f:
            info = json.load(f)
        prefix = os.path.basename(os.path.dirname(meta))
        info['prefix'], info['png'] = prefix, meta[:-5]
        info['key'] = (prefix, info['world']['file'].split('/')[-1])
        shots.append(info)
    game = {c['prefix']: c for c in clusters(game_dir(args.game))}
    # The worlds' names in the game's strings (map.capture's is the colony's name for it).
    world_names = {w['file']: w['name'] for c in game.values() for w in c['worlds']}
    for s in shots:
        s['world']['name'] = world_names.get(s['world']['file'], s['world']['name'])
    os.makedirs(os.path.join(args.out, 'new'), exist_ok=True)
    # Each asteroid's name for new/, and how many clusters it shows in there.
    for s in shots:
        name = NEW_NAMES.get(s['key']) or re.sub(r'<[^>]+>', '', s['world']['name'])
        s['asteroid'] = name if name.endswith(')') or 'Asteroid' in name else name + ' Asteroid'
    repeats = {}
    for s in shots:
        if s['key'] not in WIKI:
            repeats[s['asteroid']] = repeats.get(s['asteroid'], 0) + 1
    jobs = []
    for s in shots:
        s['cluster'] = game.get(s['prefix'], {}).get('name', s['prefix'])
        s['labels'] = list(WIKI.get(s['key']) or [])
        if not s['labels']:
            s['labels'] = ['new/' + (f'{s["cluster"]} - ' if repeats[s['asteroid']] > 1 else '') + s['asteroid'] + ' Map.jpg']
        jobs.append((s['png'], [os.path.join(args.out, n) for n in s['labels']], args.max_bytes, args.max_mp))
    with multiprocessing.Pool(args.jobs) as pool:
        results = pool.map(finish_one, jobs, chunksize=1)
    rows, renamed, made = [], [], set()
    for s, (paths, kind) in zip(shots, results):
        for label, path in zip(s['labels'], paths):
            made.add(label)
            out = os.path.relpath(path, args.out).replace(os.sep, '/')
            if out != label and not label.startswith('new/'):
                renamed.append((label, out, kind))
            rows.append(
                (
                    out,
                    s['cluster'],
                    s['prefix'],
                    s['asteroid'] if label.startswith('new/') else re.sub(r'<[^>]+>', '', s['world']['name']),
                    s['world']['file'],
                    s['world']['size'],
                    s['cell'],
                    (s['w'], s['h']),
                    kind,
                    os.path.getsize(path),
                )
            )
    missing = sorted(n for names in WIKI.values() for n in names if n not in made)
    with open(os.path.join(args.out, 'index.md'), 'w') as f:
        f.write(f'# Asteroid maps, seed {args.seed}, {args.build}\n\n')
        f.write(
            'Each world as generated from the coordinate PREFIX-{seed}-0-0-0 (default settings, no story '
            'traits, no DLC mixing), in Moono on the game build above with all DLC, captured at cycle 1 '
            'with nothing built (the welcome message still open, the game paused): the whole world, every '
            'worldgen spawn placed, no fog of war, no UI, in the game\'s own rendering, super-sized '
            '(scripts/seed-maps.py and E2eDriver\'s map.capture in the Moono repository). Worldgen '
            'matches the original game\'s cell for cell (checked on the Ceres clusters at this seed). The '
            'Lab\'s clusters (Skewed Asteroid) have a fixed coordinate, so their seed is the game\'s own (the Coordinate column).\n\n'.format(seed=args.seed)
        )
        if args.notes:
            with open(args.notes) as n:
                f.write(n.read().strip() + '\n\n')
        if renamed:
            f.write(
                '## Renamed\n\nThese replace a wiki file in another format, so they carry its name with the new '
                'extension: the pages that show the old file need their link changed to the new one.\n\n'
                '| Wiki file | New file | Why |\n|---|---|---|\n'
            )
            for old, new, kind in sorted(renamed, key=lambda r: r[0].lower()):
                if kind.startswith('WebP'):
                    why = 'lossless WebP at full size fits the upload limit (smaller and sharper than a JPEG)'
                elif old.lower().endswith('.png'):
                    why = f'a lossless file at full size is over the upload limit; {kind} at full size fits'
                else:
                    why = kind
                f.write(f'| {old} | {new} | {why} |\n')
            f.write('\n')
        f.write(
            '## Files\n\nFiles at the top level replace the wiki\'s map images of the same name (or the renamed '
            'ones above); new/ has the worlds the wiki has no map image of, or that it shows from another '
            'cluster.\n\n'
        )
        seeds = {p: c['fixed_seed'] for p, c in game.items() if c['fixed_seed'] is not None}
        f.write('| File | Cluster | Coordinate | Asteroid | World file | Cells | Pixels a cell | Image | Format | Size |\n')
        f.write('|---|---|---|---|---|---|---|---|---|---|\n')
        for label, cname, prefix, asteroid, file, size, cell, px, kind, nbytes in sorted(rows, key=lambda r: ('/' in r[0], r[0].lower())):
            f.write(
                f'| {label} | {cname} | {prefix}-{seeds.get(prefix, args.seed)}-0-0-0 | {asteroid} | {file} | {size[0]}x{size[1]} | {cell} | {px[0]}x{px[1]} | {kind} | {nbytes / 1e6:.1f} MB |\n'
            )
        if missing or NOT_MADE:
            f.write('\n## Wiki map images not reproduced\n\n')
            for n in missing:
                if n not in NOT_MADE:
                    f.write(f'- {n}: its world was not captured\n')
            for n, why in NOT_MADE.items():
                f.write(f'- {n}: {why}\n')


def main():
    p = argparse.ArgumentParser(description=__doc__.split('\n\n')[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest='cmd', required=True)
    for name in ('list', 'specs', 'finish'):
        s = sub.add_parser(name)
        s.add_argument('--game')
        if name == 'specs':
            s.add_argument('--seed', type=int, default=0)
            s.add_argument('--out', default=os.path.join(ROOT, 'out', 'maps', 'specs'))
            s.add_argument('--raw', default=os.path.join(ROOT, 'out', 'maps', 'raw'))
            s.add_argument('--game-raw', help='RAW as the player sees it (a Windows path for Windows runs)')
            s.add_argument('--screen', default='1280x720', help='the largest window, WxH (default 1280x720)')
            s.add_argument('clusters', nargs='*')
        if name == 'finish':
            s.add_argument('--seed', type=int, default=0)
            s.add_argument('--raw', default=os.path.join(ROOT, 'out', 'maps', 'raw'))
            s.add_argument('--out', default=os.path.join(ROOT, 'out', 'maps', 'final'))
            s.add_argument('--max-bytes', type=int, default=15728640, help="the wiki's upload limit (default oxygennotincluded.wiki.gg's, 15 MiB)")
            s.add_argument('--max-mp', type=float, default=64, help='the largest PNG or WebP the wiki thumbnails, in megapixels (wiki.gg: 64)')
            s.add_argument('--jobs', type=int, default=4)
            s.add_argument('--build', default='U60-766861')
            s.add_argument('--notes', help='a Markdown file added to index.md after its first paragraph (how the captures were made)')
    args = p.parse_args()
    {'list': cmd_list, 'specs': cmd_specs, 'finish': cmd_finish}[args.cmd](args)


if __name__ == '__main__':
    main()
