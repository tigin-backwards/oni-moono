"""Finding a crash zip, downloading it into a folder of its own under out/crash-zips/, and
unpacking it safely. A crash zip is untrusted data: nothing in it is run or imported, its entries
are written as plain files (no links, no paths out of the folder, no execute bits), and the
whole command runs under python3 -I."""

import os, re, shutil, stat, subprocess, urllib.parse, urllib.request, zipfile

from .common import CRASH_ZIPS, CRASHES_REPO, REPO, SCRIPTS, Failure, gh_json, safe_name, say

CRASH_ID = re.compile(r'\b(\d{4}-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])-[0-9a-f]{8})\b')
ATTACHMENT = re.compile(r'https://github\.com/user-attachments/files/\d+/[^\s)\]"\'<>]+?\.zip')
ISSUE_URL = re.compile(r'https://github\.com/([\w.-]+/[\w.-]+)/issues/(\d+)')
# The most a zip may unpack to, and the largest ratio of a big entry's size to its compressed size.
MAX_TOTAL = 16_000_000_000
MAX_ENTRIES = 2000
MAX_RATIO = 500  # deflate tops out near 1,000; a real dump compresses far less
BIG = 100_000_000  # the size from which the ratio counts


class Source:
    """Where a crash zip comes from: kind ('local', 'crash-id', 'attachment'), the folder name
    under out/crash-zips, and what the issue it was found in says (None for a bare ID or path)."""

    def __init__(self, kind, key, value, issue=None, others=()):
        self.kind, self.key, self.value, self.issue, self.others = kind, key, value, issue, list(others)


def parse_target(text):
    """(kind, value) of the command's argument: ('path', PATH), ('crash-id', ID), ('issue',
    (REPO, N))."""
    if text.lower().endswith('.zip') or os.path.sep in text and os.path.exists(text):
        return 'path', text
    m = CRASH_ID.fullmatch(text.strip())
    if m:
        return 'crash-id', m.group(1)
    m = ISSUE_URL.fullmatch(text.strip())
    if m:
        return 'issue', (m.group(1), int(m.group(2)))
    m = re.fullmatch(r'(?:(crashes|moono|oni-moono|oni-moono-crashes)\s*[#/:]?\s*|#)?(\d+)', text.strip(), re.I)
    if m:
        repo = CRASHES_REPO if m.group(1) and 'crashes' in m.group(1).lower() else REPO
        return 'issue', (repo, int(m.group(2)))
    raise Failure(f'not a crash zip, crash ID or issue: {text!r} (an issue: 177, #177, crashes#23 or its URL)')


def zips_in_text(text):
    """[(kind, value)] of the crash zips TEXT names, in order: crash IDs of private uploads, then
    GitHub attachment links."""
    found = []
    for m in CRASH_ID.finditer(text):
        if ('crash-id', m.group(1)) not in found:
            found.append(('crash-id', m.group(1)))
    for m in ATTACHMENT.finditer(text):
        if ('attachment', m.group(0)) not in found:
            found.append(('attachment', m.group(0)))
    return found


def issue_record(repo, number):
    data = gh_json('issue', 'view', str(number), '-R', repo, '--json', 'number,title,body,comments,url,state,labels')
    if not isinstance(data, dict):
        raise Failure(f'{repo}#{number}: no such issue')
    return data


def resolve(text):
    """The Source of the command's argument."""
    kind, value = parse_target(text)
    if kind == 'path':
        if not os.path.isfile(value):
            raise Failure(f'no such file: {value}')
        return Source('local', 'local-' + safe_name(os.path.splitext(os.path.basename(value))[0]), os.path.abspath(value))
    if kind == 'crash-id':
        return Source('crash-id', value, value)
    repo, number = value
    issue = issue_record(repo, number)
    texts = [issue.get('body') or ''] + [c.get('body') or '' for c in issue.get('comments') or []]
    found = [z for t in texts for z in zips_in_text(t)]
    found = list(dict.fromkeys(found))
    if not found:
        raise Failure(f'{repo}#{number} names no crash zip (no crash ID, no attached .zip)')
    zkind, zvalue = found[0]
    short = 'crashes' if repo == CRASHES_REPO else 'moono'
    if zkind == 'crash-id':
        key = zvalue
    else:
        stem = os.path.splitext(urllib.parse.unquote(zvalue.rsplit('/', 1)[1]))[0]
        key = f'{short}-{number}-' + safe_name(stem)
    issue['repo'] = repo
    return Source(zkind, key, zvalue, issue, found[1:])


def fetch(source, root=CRASH_ZIPS):
    """The crash zip's path in out/crash-zips/KEY/, downloading it into that new folder unless an
    earlier run left it there."""
    folder = os.path.join(root, source.key)
    if source.kind == 'local':
        os.makedirs(folder, exist_ok=True)
        target = os.path.join(folder, os.path.basename(source.value))
        if not os.path.exists(target):
            shutil.copyfile(source.value, target)
        return target
    if source.kind == 'crash-id':
        target = os.path.join(folder, f'OniMoono-crash-{source.value}.zip')
        if os.path.exists(target):
            say(f'crash zip: {target} (already downloaded)')
            return target
        # scripts/crash-zip knows the private release's layout (monthly releases, split parts).
        done = subprocess.run([os.path.join(SCRIPTS, 'crash-zip'), source.value, folder], capture_output=True, text=True)
        if done.returncode or not os.path.exists(target):
            raise Failure(f'crash-zip {source.value}: {(done.stderr or done.stdout).strip()[-400:]}')
        return target
    name = safe_name(urllib.parse.unquote(source.value.rsplit('/', 1)[1]))
    target = os.path.join(folder, name)
    if os.path.exists(target):
        say(f'crash zip: {target} (already downloaded)')
        return target
    os.makedirs(folder, exist_ok=True)
    request = urllib.request.Request(source.value, headers={'User-Agent': 'moono-crash/1'})
    with urllib.request.urlopen(request, timeout=120) as r, open(target + '.part', 'wb') as f:
        shutil.copyfileobj(r, f, 1 << 20)
    os.replace(target + '.part', target)
    return target


def entry_problem(info):
    """Why the zip entry INFO is not unpacked, or None: an absolute path, a drive, a parent
    folder, a link, a device; a size out of proportion to its compressed size."""
    name = info.filename.replace('\\', '/')
    if not name or '\x00' in name:
        return 'an empty or NUL name'
    if name.startswith('/') or re.match(r'^[A-Za-z]:', name):
        return 'an absolute path'
    parts = [p for p in name.split('/') if p not in ('', '.')]
    if any(p == '..' for p in parts):
        return 'a path out of the folder (..)'
    if not parts:
        return 'no name'
    mode = info.external_attr >> 16
    if mode and stat.S_IFMT(mode) not in (0, stat.S_IFREG, stat.S_IFDIR):
        return 'a link or special file'
    if info.file_size > BIG and info.compress_size and info.file_size / info.compress_size > MAX_RATIO:
        return f'{info.file_size} bytes from {info.compress_size} (a zip bomb?)'
    return None


def unpack(zip_path, dest):
    """Unpacks ZIP_PATH into DEST (made new; an earlier unpack there is replaced). Returns
    (files, refused): the unpacked paths, and [(entry name, why)] for entries left out."""
    if os.path.exists(dest):
        shutil.rmtree(dest)
    os.makedirs(dest)
    real = os.path.realpath(dest)
    files, refused, total = [], [], 0
    try:
        z = zipfile.ZipFile(zip_path)
    except zipfile.BadZipFile as e:
        raise Failure(f'{zip_path}: not a zip ({e})')
    with z:
        entries = z.infolist()
        if len(entries) > MAX_ENTRIES:
            raise Failure(f'{zip_path}: {len(entries)} entries, more than a crash zip has')
        for info in entries:
            if info.is_dir():
                continue
            why = entry_problem(info)
            if not why and total + info.file_size > MAX_TOTAL:
                why = 'past the unpack limit'
            if why:
                refused.append((info.filename, why))
                continue
            parts = [p for p in info.filename.replace('\\', '/').split('/') if p not in ('', '.')]
            path = os.path.join(dest, *parts)
            parent = os.path.realpath(os.path.dirname(path))
            if parent != real and not parent.startswith(real + os.sep):
                refused.append((info.filename, 'a path out of the folder'))
                continue
            os.makedirs(os.path.dirname(path), exist_ok=True)
            if os.path.lexists(path):
                refused.append((info.filename, 'a second entry of that name'))
                continue
            fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, 'O_NOFOLLOW', 0), 0o644)
            written = 0
            with os.fdopen(fd, 'wb') as out, z.open(info) as src:
                while True:
                    chunk = src.read(1 << 20)
                    if not chunk:
                        break
                    written += len(chunk)
                    if written > info.file_size:
                        break
                    out.write(chunk)
            if written > info.file_size:
                os.remove(path)
                refused.append((info.filename, 'longer than its header says'))
                continue
            total += written
            files.append(path)
    return files, refused
