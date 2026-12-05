"""What the subcommands share: the checkout's paths, GitHub through the gh CLI, and small helpers."""

import json, os, re, subprocess, sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
SCRIPTS = os.path.join(ROOT, 'scripts')
OUT = os.path.join(ROOT, 'out')
CACHE = os.path.join(OUT, 'moono-cache')
CRASH_ZIPS = os.path.join(OUT, 'crash-zips')
REPO = 'tigin-backwards/oni-moono'
CRASHES_REPO = 'tigin-backwards/oni-moono-crashes'


class Failure(Exception):
    """An error the command reports as one line and exit code 1."""


def say(*parts, file=None):
    print(*parts, file=file or sys.stderr, flush=True)


def gh(*args, check=True):
    """gh's stdout for ARGS."""
    try:
        done = subprocess.run(['gh', *args], capture_output=True, text=True)
    except FileNotFoundError:
        raise Failure('gh (the GitHub CLI) is not installed')
    if check and done.returncode:
        raise Failure(f'gh {" ".join(args[:3])}: {done.stderr.strip()[-400:]}')
    return done.stdout


def gh_json(*args):
    return json.loads(gh(*args) or 'null')


def safe_name(text):
    """TEXT as a file name: letters, digits, dot, dash and underscore."""
    return re.sub(r'[^\w.-]+', '_', text).strip('._') or 'x'


def run(cmd, **kw):
    return subprocess.run(cmd, capture_output=True, text=True, **kw)


def wsl_windows_temp():
    """Windows' %TEMP% as a WSL path, or None off WSL."""
    try:
        win = run(['cmd.exe', '/c', 'echo %TEMP%'], cwd='/mnt/c').stdout.strip()
        return run(['wslpath', '-u', win]).stdout.strip() or None
    except (FileNotFoundError, OSError):
        return None


def wpath(path):
    return run(['wslpath', '-w', path]).stdout.strip()
