"""runq-cleanup: run by systemd after every job (ExecStopPost), however it ended (§3.1).

- perf.wanted is removed when it names the job's shim, and the shim's players.json entries go
  (the shim does both itself when it ends normally; this covers a shim killed outright);
- players the job started in systemd scopes of their own (scripts/contain.sh with ONI_SCOPE, as
  e2e.py and qa.sh do) are stopped: the test slice's scopes whose processes carry RUNQ_JOB=<id>;
- a job that held the Windows slot: its game is killed by its run home (never by name), and so are
  the job's own games the daemon recorded (by pid and start time); then its
  Windows folder (%TEMP%\\oni-runq\\<id>) and its run homes' PlayerPrefs key are removed, unless
  --keep-home;
- cleanup.json records systemd's view of the end ($SERVICE_RESULT, $EXIT_CODE, $EXIT_STATUS),
  and the daemon frees the job's resources once it is there."""

import os, re, subprocess, time

from . import config, legacy, shim, winenv


def scope_of(pid):
    """The cgroup path of the systemd scope PID runs in (/.../oni-tests.slice/NAME.scope), or None."""
    try:
        with open(f'/proc/{pid}/cgroup') as f:
            text = f.read()
    except OSError:
        return None
    match = re.search(r'^\d+:[^:]*:(\S*/[^/\s]+\.scope)\s*$', text, re.M)
    return match.group(1) if match else None


def job_scope_paths(procs=None, job_of=legacy.job_env_of, scope=scope_of):
    """{job id: the cgroup paths of the scopes its players run in}, from one look at every
    process: those that carry RUNQ_JOB and run in a scope of the test slice (a job's other
    processes are in its unit). A process elsewhere can carry a job's id: a compiler server that
    a job's build starts through a build node of a terminal's or a Claude session's runs in that
    session's scope, which is not the job's to stop."""
    found = {}
    test_slice = f'/{config.slice_name()}/'
    for pid, _ in legacy.processes() if procs is None else procs:
        job_id = job_of(pid)
        path = scope(pid) if job_id else None
        if path and test_slice in path:
            found.setdefault(job_id, set()).add(path)
    return {job_id: sorted(paths) for job_id, paths in found.items()}


def job_scopes(job_id, procs=None):
    """The systemd scope units whose processes carry RUNQ_JOB=JOB_ID."""
    return sorted(os.path.basename(path) for path in job_scope_paths(procs).get(job_id, []))


def stop_scopes(scopes, log):
    for scope in scopes:
        r = subprocess.run(['systemctl', '--user', 'stop', scope], capture_output=True, text=True, timeout=60)
        log(f'stopped {scope}' + (f' ({r.stderr.strip()})' if r.returncode else ''))


def windows_cleanup(job, windows, log):
    """Kills the job's game by its run home(s), then removes its Windows folder."""
    if windows is None:
        log('no Windows backend: nothing to kill or remove')
        return
    env = shim.read_json(os.path.join(job['dir'], 'env.json'), {}) or {}
    for match in winenv.run_home_matches(job['id'], env):
        try:
            out = windows.kill(match)
            if out.strip():
                log(out.strip())
        except Exception as e:
            log(f'kill by {match}: {e}')
    # The games it started under a run home of their own (the daemon saw them while the job held
    # the Windows slot): by pid and start time.
    background = config.load().get('background_game_paths', [])
    matches = winenv.run_home_matches(job['id'], env)
    for g in shim.read_json(os.path.join(job['dir'], 'games.json'), []) or []:
        # Only the job's own games (an older daemon tied any game started meanwhile).
        cmd = g.get('cmdline', '')
        if winenv.background_game(cmd, background) or not any(m in cmd for m in matches):
            log(f'left {g.get("pid")} alone: not the job\'s own game')
            continue
        try:
            out = windows.kill_pid(g['pid'], g['created'])
            if out.strip():
                log(out.strip())
        except Exception as e:
            log(f'kill {g.get("pid")}: {e}')
    if job.get('keep_home'):
        log('Windows folder kept (--keep-home)')
        return
    win_temp = job.get('win_temp')
    if win_temp:
        root, _, _ = winenv.job_paths(win_temp, job['id'])
        try:
            windows.remove(root)
            log(f'removed {root}')
        except Exception as e:
            log(f'remove {root}: {e}')
        try:
            if windows.remove_test_prefs(root):
                log(f'removed the PlayerPrefs key of {root}')
        except Exception as e:
            log(f'remove the PlayerPrefs key of {root}: {e}')


def main(job_dir, windows=None, environ=None):
    environ = os.environ if environ is None else environ
    job = shim.read_json(os.path.join(job_dir, 'job.json'), {})
    grant = shim.read_json(os.path.join(job_dir, 'grant.json'), {}) or {}
    lines = []
    log = lambda s: lines.append(f'{time.strftime("%H:%M:%S")} {s}')
    lock_dir = grant.get('lock_dir')
    info = shim.read_json(os.path.join(job_dir, 'shim.json'), {}) or {}
    pid = info.get('pid')
    if lock_dir and pid:
        legacy.clear_wanted(lock_dir, pid)
        try:
            legacy.remove_players(lock_dir, pid)
        except OSError as e:
            log(f'players.json: {e}')
    try:
        stop_scopes(job_scopes(job.get('id')), log)
    except Exception as e:
        log(f'scopes: {e}')
    if job.get('windows_used'):
        if windows is None:
            windows = winenv.backend()
        windows_cleanup(job, windows, log)
    result = {
        'done': True,
        'time': time.time(),
        'service_result': environ.get('SERVICE_RESULT'),
        'exit_code': environ.get('EXIT_CODE'),
        'exit_status': environ.get('EXIT_STATUS'),
        'log': lines,
    }
    shim.write_json(os.path.join(job_dir, 'cleanup.json'), result)
    return 0
