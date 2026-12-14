#!/usr/bin/env python3
"""The real-Steam check's guard for the account it runs on (scripts/sandbox-steam-linux.sh):

  steam-account-guard.py ingame STEAM_HOME      exit 3 when the account plays ONI elsewhere
  steam-account-guard.py mark STEAM_HOME FILE   before the run: the logs' sizes, the Workshop
                                                subscription count, the Klei folder's files
  steam-account-guard.py verify STEAM_HOME FILE after it: exit 1 when the account changed

STEAM_HOME is the test client's HOME (~/steam-linux-test). `ingame` asks the Steam Web API
(GetPlayerSummaries, the key in ~/.config/moono/steam-web-api-key, never printed) and the
Windows Steam's gameprocess_log.txt; either one seeing ONI running refuses. `verify` reads what
Steam logged during the run (logs/workshop_log.txt, logs/cloud_log.txt and their .previous
copies when Steam rotated them) and fails on a subscription change, a Workshop upload, create
or delete, or a Steam Cloud upload or delete of app 457140, and on any file of the test client's
Klei folder added, changed or removed (Steam Cloud uploads from there).
"""

import json
import os
import re
import sys
import urllib.parse
import urllib.request

APP = '457140'
HERE = os.path.dirname(os.path.abspath(__file__))


def logs(home):
    return os.path.join(home, '.steam', 'debian-installation', 'logs')


def klei(home):
    return os.path.join(home, '.config', 'unity3d', 'Klei')


def account(home):
    """The signed-in account's Steam ID (loginusers.vdf's MostRecent)."""
    path = os.path.join(home, '.steam', 'debian-installation', 'config', 'loginusers.vdf')
    text = open(path, encoding='utf-8', errors='replace').read()
    for m in re.finditer(r'"(\d{17})"\s*\{([^}]*)\}', text):
        if re.search(r'"MostRecent"\s*"1"', m.group(2)):
            return m.group(1)
    ids = re.findall(r'"(\d{17})"\s*\{', text)
    return ids[0] if len(ids) == 1 else None


def ingame(home):
    sys.path.insert(0, HERE)
    from runqlib import winenv

    tracked = winenv.read_steam_tracked()
    if tracked:
        print(f"the Windows Steam runs ONI (pids {sorted(tracked)}): not started")
        return 3
    key_file = os.path.expanduser('~/.config/moono/steam-web-api-key')
    steamid = account(home)
    if not steamid or not os.path.exists(key_file):
        print('cannot ask the Steam Web API (no account in loginusers.vdf or no key): not started')
        return 3
    key = open(key_file).read().strip()
    url = 'https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?' + urllib.parse.urlencode({'key': key, 'steamids': steamid})
    try:
        with urllib.request.urlopen(url, timeout=20) as r:
            players = json.load(r)['response']['players']
    except Exception as e:  # the URL holds the key: name the error's kind only
        print(f'the Steam Web API did not answer ({type(e).__name__}): not started')
        return 3
    if not players:
        print('the Steam Web API knows no such account: not started')
        return 3
    game = players[0].get('gameid')
    if game:
        print(f"the account is in a game (app {game}) now: not started")
        return 3
    print(f"the account is in no game (Web API, personastate {players[0].get('personastate')}); the Windows Steam tracks no ONI")
    return 0


def snapshot(root):
    files = {}
    for d, _, names in os.walk(root):
        for n in names:
            p = os.path.join(d, n)
            try:
                st = os.lstat(p)
            except OSError:
                continue
            files[p] = [st.st_size, st.st_mtime_ns]
    return files


def subscriptions(text):
    """The last subscription count Steam logged for the app."""
    found = re.findall(
        rf'\[AppID {APP}\] (?:Subscribed items (?:did not change|changed)\. Number of items: (\d+)|Item info for (\d+) item\(s\) \(full list\))', text
    )
    return int(next(x for x in found[-1] if x)) if found else None


def read(path):
    try:
        return open(path, encoding='utf-8', errors='replace').read()
    except OSError:
        return ''


def since(path, size):
    """What Steam appended to PATH after it was SIZE bytes, across one rotation."""
    now = os.path.getsize(path) if os.path.exists(path) else 0
    if now >= size:
        with open(path, 'rb') as f:
            f.seek(size)
            return f.read().decode('utf-8', 'replace')
    prev = path.replace('.txt', '.previous.txt')
    with open(prev, 'rb') as f:
        f.seek(size)
        head = f.read().decode('utf-8', 'replace')
    return head + read(path)


def mark(home, out):
    d = logs(home)
    state = {
        'sizes': {n: os.path.getsize(os.path.join(d, n)) for n in ('workshop_log.txt', 'cloud_log.txt') if os.path.exists(os.path.join(d, n))},
        'subscriptions': subscriptions(read(os.path.join(d, 'workshop_log.txt'))),
        'klei': snapshot(klei(home)),
    }
    if state['subscriptions'] is None:
        print('no subscription count in workshop_log.txt: not started')
        return 1
    with open(out, 'w') as f:
        json.dump(state, f)
    print(f"before: {state['subscriptions']} Workshop subscriptions, {len(state['klei'])} files in the test client's Klei folder")
    return 0


WORKSHOP_CHANGES = re.compile(
    r'Subscribed to item|Unsubscribed from item|Subscribed items changed|added subscribed item|removing unsubscribed item'
    r'|Upload starting|Upload finished|Create new workshop item|DeleteItem request|requested by app',
    re.I,
)
CLOUD_CHANGES = re.compile(r'upload|delet|forget', re.I)
CLOUD_SAME = re.compile(r'Upload complete in build list|remotecache\.vdf')


def verify(home, marked):
    state = json.load(open(marked))
    d = logs(home)
    bad = []
    workshop = since(os.path.join(d, 'workshop_log.txt'), state['sizes'].get('workshop_log.txt', 0))
    run = [l for l in workshop.splitlines() if f'[AppID {APP}]' in l]
    after = subscriptions(read(os.path.join(d, 'workshop_log.txt')))
    logged = subscriptions(workshop)
    print(f"after: {after} Workshop subscriptions ({'logged during the run' if logged is not None else 'none logged during the run: the last before'})")
    if after != state['subscriptions']:
        bad.append(f"Workshop subscriptions {state['subscriptions']} before, {after} after")
    bad += [f'workshop_log: {l.strip()}' for l in run if WORKSHOP_CHANGES.search(l)]
    lines = since(os.path.join(d, 'cloud_log.txt'), state['sizes'].get('cloud_log.txt', 0)).splitlines()
    cloud = [l for l in lines if f'[AppID {APP}]' in l]
    bad += [f'cloud_log: {l.strip()}' for l in cloud if CLOUD_CHANGES.search(l) and not CLOUD_SAME.search(l)]
    # Steam's exit sync lists each file as "Persisting file"; one it uploads is not followed by
    # "Skipping un-modified file" or "File is in sync". Steam cuts a long list short with a
    # "..." line: the files after it are judged by the Klei folder's snapshot below.
    for i, l in enumerate(lines):
        if f'[AppID {APP}]' in l and 'Persisting file' in l:
            nxt = lines[i + 1] if i + 1 < len(lines) else ''
            if not re.search(r'Skipping un-modified file|File is in sync|\] \.\.\.$', nxt):
                bad.append(f'cloud_log (not skipped): {l.strip()}')
    print(f'cloud_log: {len(cloud)} lines of app {APP} during the run, {sum(1 for l in cloud if "Skipping un-modified" in l)} files skipped as un-modified')
    now = snapshot(klei(home))
    for p in sorted(set(now) | set(state['klei'])):
        if p not in now:
            bad.append(f'removed from the test client\'s Klei folder: {p}')
        elif p not in state['klei']:
            bad.append(f'added to the test client\'s Klei folder: {p}')
        elif now[p] != state['klei'][p]:
            bad.append(f'changed in the test client\'s Klei folder: {p}')
    for b in bad:
        print('FAIL ' + b)
    if bad:
        print(f'FAIL the account may have changed: {len(bad)} finding(s) above')
        return 1
    print('ok   the account unchanged: subscriptions, Workshop, Steam Cloud and the Klei folder as before')
    return 0


def main():
    if len(sys.argv) < 3 or sys.argv[1] not in ('ingame', 'mark', 'verify') or (sys.argv[1] != 'ingame' and len(sys.argv) != 4):
        sys.exit(__doc__)
    home = sys.argv[2]
    if sys.argv[1] == 'ingame':
        return ingame(home)
    if sys.argv[1] == 'mark':
        return mark(home, sys.argv[3])
    return verify(home, sys.argv[3])


if __name__ == '__main__':
    sys.exit(main())
