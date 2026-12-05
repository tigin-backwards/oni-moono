"""Likely duplicates of a crash among the issues of oni-moono and oni-moono-crashes: matched by
the crash window's signature, the faulting module and offset, the top managed frames and the
exception type. Issue text is data: it is only matched against, never followed."""

import json, os, re, time

from .common import CACHE, CRASHES_REPO, REPO, gh_json

MODOFF = re.compile(r'\b([\w.-]+\.(?:dll|exe|so(?:\.\d+)*|dylib))\+0x([0-9A-Fa-f]+)')
FRAME = re.compile(r'\bat ([\w.+`<>|$-]+?(?:\.\.?c?ctor)?)\s*\(')
EXC = re.compile(r'\b((?:[\w]+\.)*\w*Exception)\b')
CODE = re.compile(r'\b(0x[0-9A-Fa-f]{8}|SIG[A-Z]{2,7})\b')
# Frames on every crash's way down: they tell crashes apart no more than the code does.
COMMON_FRAMES = {
    'OniMoono.Host.Program.Main',
    'OniMoono.Host.Player.Run',
    'OniMoono.Engine.PlayerLoop.RunFrame',
    'OniMoono.Engine.Lifecycle.Invoke',
    'OniMoono.Engine.BehaviourManager.RunStarts',
    'OniMoono.Engine.BehaviourManager+PhaseList.Run',
    'System.AppContext.OnUnhandledException',
    'System.Runtime.EH.DispatchEx',
    'KMonoBehaviour.Spawn',
}
SIGNATURE = re.compile(r'\*\*Signature\*\*\s*```text\n(.*?)```', re.S)
TTL = 600


def features(text, signature=None, title=None):
    """What identifies a crash in TEXT (a crash record, or an issue's body)."""
    modoffs = [f'{m.group(1)}+0x{m.group(2).upper()}' for m in MODOFF.finditer(text)]
    frames = []
    for m in FRAME.finditer(text):
        name = m.group(1)
        if name not in COMMON_FRAMES and name not in frames:
            frames.append(name)
    exceptions = list(dict.fromkeys(e for e in EXC.findall(text) if e != 'Exception'))
    codes = list(dict.fromkeys(c.upper() if c.startswith('0x') else c for c in CODE.findall(text)))
    hang = bool(re.search(r'not answering|stopped answering|0xCFFFFFFF|\bhang\b', text, re.I))
    return {
        'title': (title or '').strip() or None,
        'signature': (signature or '').strip() or None,
        'modoff': modoffs[0] if modoffs else None,
        'frames': frames[:4],
        'exceptions': exceptions[:2],
        'codes': codes[:2],
        'hang': hang,
    }


def issue_features(issue):
    body = issue.get('body') or ''
    m = SIGNATURE.search(body)
    return features(body, m.group(1) if m else None, issue.get('title'))


def score(mine, theirs):
    """(points, reasons) of how alike two crashes' features are."""
    points, reasons = 0, []
    if mine['signature'] and theirs['signature'] and mine['signature'] == theirs['signature']:
        points += 10
        reasons.append('same signature')
    elif mine['title'] and mine['title'] == theirs['title']:
        points += 4
        reasons.append('same title')
    if mine['modoff'] and mine['modoff'] == theirs['modoff']:
        points += 8
        reasons.append(f'same fault {mine["modoff"]}')
    elif mine['modoff'] and theirs['modoff'] and mine['modoff'].split('+')[0] == theirs['modoff'].split('+')[0]:
        points += 2
        reasons.append(f'same module {mine["modoff"].split("+")[0]}')
    shared = [f for f in mine['frames'][:3] if f in theirs['frames'][:4]]
    if shared:
        points += 3 * len(shared) + (3 if mine['frames'][:1] == theirs['frames'][:1] else 0)
        reasons.append('frames ' + ', '.join(shared))
    common = [e for e in mine['exceptions'] if e in theirs['exceptions']]
    if common:
        points += 2
        reasons.append(common[0])
    if set(mine['codes']) & set(theirs['codes']):
        points += 1
    if mine['hang'] and theirs['hang']:
        points += 2
        reasons.append('both hangs')
    return points, reasons


def issues(repo, cache=CACHE, fetch=None):
    """REPO's issues (open and closed: number, title, body, state, url), cached for TTL seconds."""
    path = os.path.join(cache, 'issues', repo.replace('/', '_') + '.json')
    if os.path.exists(path) and time.time() - os.path.getmtime(path) < TTL:
        with open(path, encoding='utf-8') as f:
            return json.load(f)
    data = (fetch or gh_json)('issue', 'list', '-R', repo, '--state', 'all', '--limit', '2000', '--json', 'number,title,body,state,url')
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path + '.tmp', 'w', encoding='utf-8') as f:
        json.dump(data, f)
    os.replace(path + '.tmp', path)
    return data


def find(mine, exclude=(), repos=(REPO, CRASHES_REPO), limit=8, minimum=4, load=issues):
    """[{repo, number, title, state, url, points, reasons}] of the likely duplicates, best first."""
    found = []
    for repo in repos:
        for issue in load(repo):
            if (repo, issue.get('number')) in exclude:
                continue
            points, reasons = score(mine, issue_features(issue))
            if points >= minimum:
                found.append(
                    {
                        'repo': repo,
                        'number': issue['number'],
                        'title': issue.get('title'),
                        'state': issue.get('state'),
                        'url': issue.get('url'),
                        'points': points,
                        'reasons': reasons,
                    }
                )
    found.sort(key=lambda r: (-r['points'], -r['number']))
    return found[:limit]


def issue_naming(crash_id, load=issues):
    """The crashes-repo issue whose body names the private upload CRASH_ID, or None."""
    for issue in load(CRASHES_REPO):
        if crash_id in (issue.get('body') or ''):
            return dict(issue, repo=CRASHES_REPO)
    for issue in load(REPO):
        if crash_id in (issue.get('body') or ''):
            return dict(issue, repo=REPO)
    return None
