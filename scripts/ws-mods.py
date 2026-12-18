#!/usr/bin/env python3
"""Workshop mods, downloaded by SteamCMD, installed into a run home as Local mods.
  scripts/ws-mods.py download ID...       fetch items with SteamCMD (anonymous login), then those
                                          it does not deliver with DepotDownloader
  scripts/ws-mods.py profile OUT ID...    unpack each item into out/ws/ID, and write OUT/Local/ID and
                                          OUT/mods.json (OUT is a run home's mods folder)
Items are Steam's legacy zips (Windows paths) or plain folders; a mod's archived_versions are
kept, as KMod picks the right one. Anonymous SteamCMD gives "No Connection" for some newer
uploads; DepotDownloader fetches those with the saved login (-remember-password, stdin closed; a
refused login stops the download) as plain files, its .DepotDownloader folder left out when they
are unpacked, and records each item's upload handle (its manifest) for the mod gate. Mods are installed as Local mods, the nearest to a Workshop subscription: Dev mods
get KMod's developer checks (ModDevLogError turns a deprecated mod_info.yaml key into an error),
which subscribers never see. A Local mod's version is its folder name's Mono string hash, as KMod
computes it (Local.Subscribe), or KMod disables it as changed. Every mod passes the mod gate
(scripts/mod-gate.py) before it is installed: profile installs none of them when it skips one.

Environment:
  ONI_STEAMCMD       SteamCMD's folder, holding steamcmd.sh (default out/local-tools/steamcmd, the
                     main checkout's in a worktree that has none)
  ONI_STEAMCMD_SNAP  the snap whose shell runs SteamCMD (default steam, where its 32-bit
                     libraries are); empty runs steamcmd.sh directly
  ONI_DEPOTDOWNLOADER  DepotDownloader's folder, holding DepotDownloader.exe (default
                     /mnt/e/oni-builds/depotdownloader); its items go to its ws/ folder
  ONI_WS             where items are unpacked (default out/ws)"""

import json, os, re, shutil, subprocess, sys, zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def main_checkout(root=ROOT):
    """The repository's main checkout (the folder of git's common directory), ROOT itself there;
    None when git does not tell."""
    try:
        common = subprocess.run(['git', '-C', root, 'rev-parse', '--path-format=absolute', '--git-common-dir'], capture_output=True, text=True).stdout.strip()
    except OSError:
        return None
    return os.path.dirname(common) if common else None


def steamcmd_folder(env=os.environ, root=ROOT, main=main_checkout):
    """ONI_STEAMCMD, else this checkout's out/local-tools/steamcmd when it holds steamcmd.sh, else
    the main checkout's when that one does: a fresh worktree has none, and without SteamCMD every
    item went to DepotDownloader."""
    if env.get('ONI_STEAMCMD'):
        return env['ONI_STEAMCMD']
    own = os.path.join(root, 'out', 'local-tools', 'steamcmd')
    if os.path.exists(os.path.join(own, 'steamcmd.sh')):
        return own
    shared = main(root)
    shared = shared and os.path.join(shared, 'out', 'local-tools', 'steamcmd')
    return shared if shared and os.path.exists(os.path.join(shared, 'steamcmd.sh')) else own


STEAMCMD = steamcmd_folder()
SNAP = os.environ.get('ONI_STEAMCMD_SNAP', 'steam')
CONTENT = os.path.join(STEAMCMD, 'dl', 'steamapps', 'workshop', 'content', '457140')
WS = os.environ.get('ONI_WS') or os.path.join(ROOT, 'out', 'ws')
DEPOTDL = os.environ.get('ONI_DEPOTDOWNLOADER') or '/mnt/e/oni-builds/depotdownloader'
DEPOTDL_CONTENT = os.path.join(DEPOTDL, 'ws')
DEPOTDL_HANDLES = os.path.join(DEPOTDL_CONTENT, 'handles.json')  # {id: upload handle}, mod-gate.py reads it
DEPOTDL_LOGIN = 'qigit'
DEPOTDL_META = '.DepotDownloader'  # DepotDownloader's manifests and state, not the mod's


def has_files(path):
    return os.path.isdir(path) and any(f != DEPOTDL_META for f in os.listdir(path))


def downloaded(i):
    """Whether item I is unpacked in out/ws or downloaded by SteamCMD or DepotDownloader."""
    return os.path.isdir(os.path.join(WS, i)) or has_files(os.path.join(CONTENT, i)) or has_files(os.path.join(DEPOTDL_CONTENT, i))


class LoginRefused(Exception):
    pass


def depotdownloader(i):
    """Item I fetched by DepotDownloader into DEPOTDL_CONTENT/I, its upload handle recorded; the
    handle, or None when it failed (no folder is left). LoginRefused when the saved login is."""
    dest = os.path.join(DEPOTDL_CONTENT, i)
    os.makedirs(dest, exist_ok=True)
    win = subprocess.run(['wslpath', '-w', dest], capture_output=True, text=True, check=True).stdout.strip()
    cmd = ['./DepotDownloader.exe', '-app', '457140', '-pubfile', i, '-username', DEPOTDL_LOGIN, '-remember-password', '-dir', win]
    try:
        done = subprocess.run(cmd, cwd=DEPOTDL, stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=900)
        out = done.stdout + done.stderr
    except subprocess.TimeoutExpired:
        out = "Logging in... Done!\ntimed out after 900 s"
    manifest = re.search(r'^Manifest (\d+) \(', out, re.M)
    if 'Total downloaded' in out and manifest:  # its exit code does not tell
        handles = json.load(open(DEPOTDL_HANDLES)) if os.path.exists(DEPOTDL_HANDLES) else {}
        handles[i] = manifest.group(1)
        with open(DEPOTDL_HANDLES + '.tmp', 'w') as f:
            json.dump(handles, f, indent=1, sort_keys=True)
        os.replace(DEPOTDL_HANDLES + '.tmp', DEPOTDL_HANDLES)
        return manifest.group(1)
    shutil.rmtree(dest, ignore_errors=True)
    if not re.search(r'^Logging .* Done!', out, re.M | re.S):
        raise LoginRefused(f'DepotDownloader did not sign in with the saved login for {DEPOTDL_LOGIN}; sign in again by hand')
    lines = [line for line in out.splitlines() if line.strip()]
    print(f'{i}: DepotDownloader failed: {lines[-1][:140]}')
    return None


def download(ids):
    steamcmd(ids)
    for i in ids:
        if not has_files(os.path.join(CONTENT, i)):
            handle = depotdownloader(i)
            if handle:
                print(f'{i}: downloaded with DepotDownloader (upload {handle})')


def steamcmd(ids):
    args = f'+force_install_dir {STEAMCMD}/dl +login anonymous ' + ' '.join(f'+workshop_download_item 457140 {i}' for i in ids)
    shell = f'cd {STEAMCMD} && ./steamcmd.sh {args} +quit'
    cmd = ['snap', 'run', '--shell', SNAP, '-c', shell] if SNAP else ['bash', '-c', shell]
    out = subprocess.run(cmd, capture_output=True, text=True).stdout
    for line in out.splitlines():
        line = re.sub(r'\x1b\[[0-9;]*m', '', line)
        if 'Success' in line or 'ERROR' in line or 'ailed' in line:
            print(line[:140])


def main_ws():
    """out/ws of the repository's main checkout, where items unpacked earlier and the local
    builds not on the Workshop (Fast Track's, 9000000001) are kept; None in the main checkout."""
    main = main_checkout()
    ws = os.path.join(main, 'out', 'ws') if main else None
    return ws if ws and os.path.realpath(ws) != os.path.realpath(WS) else None


def unpack(i):
    """out/ws/I, unpacked from SteamCMD's download, else DepotDownloader's, else copied from the
    main checkout's out/ws; None when none has it (the mod gate then skips it as not downloaded). An empty folder
    (what a failed unpack left) is no copy: it is filled again."""
    dest = os.path.join(WS, i)
    if os.path.isdir(dest):
        if os.listdir(dest):
            return dest
        os.rmdir(dest)
    src = os.path.join(CONTENT, i)
    if not has_files(src):
        src = os.path.join(DEPOTDL_CONTENT, i)
    files = [f for f in os.listdir(src) if f != DEPOTDL_META] if os.path.isdir(src) else []
    bins = [f for f in files if f.endswith('.bin')] if src.startswith(CONTENT + os.sep) else []
    shared = main_ws()
    shared = os.path.join(shared, i) if shared else None
    if not files and not (shared and os.path.isdir(shared) and os.listdir(shared)):
        return None
    tmp = dest + '.unpacking'
    shutil.rmtree(tmp, ignore_errors=True)
    os.makedirs(tmp)
    if bins:
        z = zipfile.ZipFile(os.path.join(src, bins[0]))
        for info in z.infolist():
            parts = [p for p in info.filename.replace('\\', '/').split('/') if p not in ('', '.')]
            if not parts or '..' in parts or ':' in parts[0]:
                continue  # an entry that would land outside the mod's folder
            path = os.path.join(tmp, *parts)
            if info.filename.endswith(('/', '\\')):
                os.makedirs(path, exist_ok=True)
                continue
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, 'wb') as f:
                f.write(z.read(info))
    elif files:  # a plain folder (newer uploads, and every DepotDownloader download)
        for f in files:
            subprocess.run(['cp', '-r', os.path.join(src, f), tmp], check=True)
    else:  # the main checkout's copy, which the mod gate checks here as any other
        subprocess.run(['cp', '-r', shared + '/.', tmp], check=True)
    os.replace(tmp, dest)
    return dest


def mono_hash(s):
    """string.GetHashCode as Unity's 64-bit Mono computes it: the .NET Framework 64-bit algorithm,
    as OniMoono.Engine.MonoStringHash (checked against the original player)."""

    def i32(x):
        x &= 0xFFFFFFFF
        return x - (1 << 32) if x & 0x80000000 else x

    h1 = h2 = 5381
    for i in range(0, len(s), 2):
        h1 = i32(((h1 << 5) + h1) ^ ord(s[i]))
        if i + 1 < len(s):
            h2 = i32(((h2 << 5) + h2) ^ ord(s[i + 1]))
    return i32(h1 + h2 * 1566083941)


def yaml_value(text, key):
    m = re.search(rf'^{key}:\s*["\']?(.*?)["\']?\s*$', text, re.M)
    return m.group(1) if m else None


class GateSkipped(Exception):
    """Mods the mod gate skipped: {id: its verdict}."""

    def __init__(self, skipped):
        self.skipped = skipped
        super().__init__('skipped by the mod gate: ' + '; '.join(f'{i}: {v["reason"]}' for i, v in skipped.items()))


def gate(ids, ws=None):
    """{id: verdict} from the mod gate (scripts/mod-gate.py, run isolated, as it reads downloaded
    files) for the mods IDS unpacked in WS (default ONI_WS, else out/ws)."""
    if not ids:
        return {}
    done = subprocess.run(
        [sys.executable, '-I', os.path.join(ROOT, 'scripts', 'mod-gate.py'), '--json', *ids],
        capture_output=True,
        text=True,
        env=dict(os.environ, ONI_WS=ws or WS, ONI_STEAMCMD=STEAMCMD, ONI_DEPOTDOWNLOADER=DEPOTDL),
    )
    try:
        verdicts = json.loads(done.stdout.strip().splitlines()[-1])
    except (IndexError, ValueError):
        verdicts = {}
    failed = {'verdict': 'skip', 'reason': f'the mod gate gave no verdict: {done.stderr.strip()[-300:]}'}
    return {i: verdicts.get(i) or dict(failed, id=i) for i in ids}


def profile(out, ids):
    for i in ids:
        unpack(i)
    skipped = {i: v for i, v in gate(list(ids)).items() if v['verdict'] != 'pass'}
    if skipped:
        raise GateSkipped(skipped)
    os.makedirs(os.path.join(out, 'Local'), exist_ok=True)
    os.makedirs(os.path.join(out, 'config'), exist_ok=True)
    mods = []
    for i in ids:
        src = os.path.join(WS, i)
        dest = os.path.join(out, 'Local', i)
        if not os.path.exists(dest):
            subprocess.run(['cp', '-r', src, dest], check=True)
        yaml = os.path.join(dest, 'mod.yaml')
        text = open(yaml, encoding='utf-8-sig', errors='replace').read() if os.path.exists(yaml) else ''
        static = yaml_value(text, 'staticID') or i
        title = yaml_value(text, 'title') or i
        mods.append(
            {
                'label': {'distribution_platform': 0, 'id': i, 'title': title, 'version': mono_hash(i)},
                'status': 1,
                'enabled': True,
                'enabledForDlc': ['', 'EXPANSION1_ID'],
                'crash_count': 0,
                'reinstall_path': None,
                'staticID': static,
            }
        )
        print(i, static, '|', title)
    json.dump({'version': 1, 'mods': mods, 'mod_load_in_progress': False}, open(os.path.join(out, 'mods.json'), 'w'))


if __name__ == '__main__':
    if len(sys.argv) < 3 or sys.argv[1] not in ('download', 'profile'):
        sys.exit(__doc__)
    if sys.argv[1] == 'download':
        try:
            download(sys.argv[2:])
        except LoginRefused as e:
            sys.exit(str(e))
    else:
        try:
            profile(sys.argv[2], sys.argv[3:])
        except GateSkipped as e:
            sys.exit(str(e))
