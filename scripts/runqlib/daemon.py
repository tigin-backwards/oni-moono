"""runqd: owns the machine's shared resources and makes every scheduling decision (§3).

One process: a selectors event loop on a Unix socket (JSON lines), plus a worker thread for slow
probes (PowerShell takes 0.5-1 s; the CPU sample 5 s). Jobs run as transient systemd services
(runq-<id>-<attempt>.service in oni-tests.slice), started by the daemon, not by the caller's
shell; they do not depend on the daemon, which finds them again by unit name after a restart.

Protocol: one JSON object a line each way. Requests carry "op":
  submit {job fields, wait}       -> {ok, id, dir} then, with wait, events {event: started|end}
  wait {id}                       -> events until {event: end, exit, reason}
  cancel {id}                     -> {ok}
  show {id}                       -> {ok, job}
  status {owner?}                 -> {ok, status}
  history {owner?, since?}        -> {ok, jobs}
  phase {id, needs, kind, token}  -> {ok, env} once the new grant holds (from inside a job)
  hold {resource, seconds?, reason?, by} -> {ok, until}; release {resource, by} -> {ok, released}
  ping                            -> {ok, version, pid}
"""

import contextlib, fcntl, json, math, os, selectors, shutil, signal, socket, subprocess, sys, threading, time, traceback

from . import cleanup, config, legacy, sched, shim, store, winenv

EXIT_TIMEOUT, EXIT_KILLED, EXIT_REFUSED, EXIT_LOST, EXIT_NO_DAEMON = 124, 137, 75, 76, 69
TERMINAL = ('done', 'cancelled', 'lost')


def log(*parts):
    print(time.strftime('%Y-%m-%d %H:%M:%S'), *parts, file=sys.stderr, flush=True)


def boot_id():
    try:
        with open('/proc/sys/kernel/random/boot_id') as f:
            return f.read().strip()
    except OSError:
        return ''


class Conn:
    def __init__(self, sock):
        self.sock, self.buf, self.out = sock, b'', b''
        self.closed = False

    def send(self, obj):
        if self.closed:
            return
        try:
            self.sock.sendall((json.dumps(obj) + '\n').encode())
        except OSError:
            self.closed = True


class Worker(threading.Thread):
    """Slow probes off the event loop: the Windows side and the machine's CPU outside runq."""

    def __init__(self, daemon):
        super().__init__(daemon=True)
        self.d = daemon
        self.lock = threading.Lock()
        self.want_windows = threading.Event()
        self.games, self.games_at = [], 0.0
        self.ext_cpu, self.win_temp = 0.0, None
        self.cgroups = []  # the cgroup folders of the runq jobs' units and players' scopes, set by the loop
        self.boost_matches = []  # (job id, ('match', text) or ('pid', pid, created), priority), set by the loop
        self.boosted = set()
        self.stop = False
        # The WSL interop socket jobs use (winenv.choose_interop), and when it was chosen.
        self.interop, self.interop_at = None, 0.0

    @staticmethod
    def cgroup_usecs(paths):
        """{cgroup folder: its CPU time in microseconds} of the PATHS that still exist."""
        found = {}
        for path in paths:
            try:
                with open(os.path.join(path, 'cpu.stat')) as f:
                    for line in f:
                        if line.startswith('usage_usec'):
                            found[path] = int(line.split()[1])
            except (OSError, ValueError, IndexError):
                pass
        return found

    def cgroup_usec(self, paths):
        return sum(self.cgroup_usecs(paths).values())

    @staticmethod
    def spent_usec(before, after):
        """The CPU time the cgroups in both samples (cgroup_usecs) spent between them. A cgroup
        that ended in between is left out: its whole lifetime would otherwise count against the
        sample, and the cores busy outside runq would read hundreds for one sample."""
        return sum(after[path] - usec for path, usec in before.items() if path in after)

    def pick_interop(self, w, now):
        if self.interop and os.path.exists(self.interop) and w.prefers_system32(self.interop) is False:
            self.interop_at = now
            return
        chosen = winenv.choose_interop(winenv.interop_sockets(), w.prefers_system32)
        if chosen != self.interop:
            log(
                f'interop: jobs start Windows processes through {chosen}'
                if chosen
                else 'interop: no WSL session socket starts Windows processes without PreferSystem32Images; Windows jobs wait'
            )
        with self.lock:
            self.interop, self.interop_at = chosen, now
        self.d.wake()

    def run(self):
        w = self.d.windows
        if w is not None:
            try:
                self.win_temp = w.temp()
            except Exception as e:
                log(f'windows: no %TEMP%: {e}')
        last_win = 0.0
        while not self.stop:
            try:
                with self.lock:
                    paths = list(self.cgroups)
                b0, t0 = legacy.machine_busy_sample()
                c0 = self.cgroup_usecs(paths)
                start = time.monotonic()
                self.want_windows.wait(2 if self.d.windows_running else 5)
                b1, t1 = legacy.machine_busy_sample()
                c1 = self.cgroup_usecs(paths)
                secs = max(time.monotonic() - start, 0.1)
                ncpu = os.cpu_count() or 1
                busy = ncpu * (b1 - b0) / max(t1 - t0, 1)
                ours = self.spent_usec(c0, c1) / 1e6 / secs
                with self.lock:
                    self.ext_cpu = max(0.0, busy - ours)
                now = time.monotonic()
                # The socket in use is probed again every 5 minutes (a PowerShell start each time).
                if w is not None and (self.interop is None or not os.path.exists(self.interop) or now - self.interop_at >= 300):
                    self.pick_interop(w, now)
                # While a Windows job runs, often: a game that breaks the Windows rules is stopped
                # as it starts.
                period = 2 if self.d.windows_running else 30 if self.d.windows_relevant else 300
                if w is not None and (self.want_windows.is_set() or now - last_win >= period):
                    self.want_windows.clear()
                    last_win = now
                    games = w.games()
                    with self.lock:
                        self.games, self.games_at = games, time.time()
                        boosts = list(self.boost_matches)
                    for job_id, target, priority in boosts:
                        for g in games:
                            if (job_id, g.get('pid')) in self.boosted:
                                continue
                            if target[0] == 'match' and target[1] in g.get('cmdline', ''):
                                out = w.boost(target[1], priority)
                            elif target[0] == 'pid' and g.get('pid') == target[1] and g.get('created') == target[2]:
                                out = w.boost_pid(target[1], target[2], priority)
                            else:
                                continue
                            log(f'{job_id}: {out.strip()}')
                            self.boosted.add((job_id, g.get('pid')))
                    self.d.wake()
            except Exception:
                log('worker: ' + traceback.format_exc())
                time.sleep(5)


class Daemon:
    def __init__(self, cfg=None, windows='default', units=None):
        self.cfg = cfg or config.load()
        self.state_dir = config.state_dir()
        self.runs_dir = config.runs_dir()
        self.lock_dir = config.legacy_dir()
        self.prefix = config.unit_prefix()
        self.slice = config.slice_name()
        self.install = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        self.runq = os.path.join(self.install, 'runq')
        self.windows = winenv.backend() if windows == 'default' else windows
        self.store = store.Store(os.path.join(self.state_dir, 'runq.db'))
        self.sel = selectors.DefaultSelector()
        self.waiters = {}  # job id -> [Conn]
        self.phase_waiters = {}  # job id -> Conn
        self.reasons, self.starts, self.order = {}, {}, []
        self.deadlines = {}  # job id -> monotonic deadline
        self.idle = {}  # job id -> [(monotonic, usec)]
        self.warnings = {}  # job id -> [text]
        self.unit_checked = 0.0
        self.scanned = 0.0
        self.external, self.lanes_free = sched.External(), ()
        self.stall = None  # {'since', 'jobs'}: nothing runs, due jobs wait only on what runs outside runq
        self.retention_at = 0.0
        self.windows_relevant = False
        self.user_in_oni = False  # a game of the user's runs (winenv.user_playing), as of the last pass
        self.windows_running = False
        self.wake_r, self.wake_w = os.pipe()
        os.set_blocking(self.wake_r, False)
        os.set_blocking(self.wake_w, False)
        self.dirty = True
        self.worker = Worker(self)
        self.stopping = False
        self.version = self.read_version()
        self.wanted_written = False

    def read_version(self):
        try:
            with open(os.path.join(self.install, 'VERSION')) as f:
                return f.read().strip()
        except OSError:
            return 'dev'

    def wake(self):
        try:
            os.write(self.wake_w, b'x')
        except OSError:
            pass

    # ------------------------------------------------------------ start-up

    def serve(self):
        os.makedirs(self.state_dir, exist_ok=True)
        os.makedirs(self.runs_dir, exist_ok=True)
        self.lockf = open(os.path.join(self.state_dir, 'runqd.lock'), 'a+')
        try:
            fcntl.flock(self.lockf, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            self.lockf.seek(0)
            print(f'runqd: another daemon runs (pid {self.lockf.read().strip() or "?"})', file=sys.stderr)
            return 1
        self.lockf.truncate(0)
        self.lockf.write(str(os.getpid()))
        self.lockf.flush()
        path = config.socket_path()
        if os.path.exists(path):
            os.unlink(path)
        self.server = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        old = os.umask(0o177)
        self.server.bind(path)
        os.umask(old)
        os.chmod(path, 0o600)
        self.server.listen(64)
        self.server.setblocking(False)
        self.sel.register(self.server, selectors.EVENT_READ, 'accept')
        self.sel.register(self.wake_r, selectors.EVENT_READ, 'wake')
        signal.signal(signal.SIGTERM, lambda *a: setattr(self, 'stopping', True))
        signal.signal(signal.SIGINT, lambda *a: setattr(self, 'stopping', True))
        self.reconcile()
        self.worker.start()
        log(f'runqd {self.version} up, pid {os.getpid()}, state {self.state_dir}, units {self.prefix}-*, slice {self.slice}')
        while not self.stopping:
            for key, _ in self.sel.select(timeout=0.25 if self.deadlines else 1.0):
                if key.data == 'accept':
                    self.accept()
                elif key.data == 'wake':
                    try:
                        while os.read(self.wake_r, 4096):
                            pass
                    except BlockingIOError:
                        pass
                    self.dirty = True
                else:
                    self.readable(key.data)
            try:
                self.tick()
            except Exception:
                log('tick: ' + traceback.format_exc())
        self.worker.stop = True
        if self.wanted_written:
            legacy.clear_wanted(self.lock_dir, os.getpid())
        self.server.close()
        with contextlib.suppress(OSError):
            os.unlink(path)
        log('runqd stopped (jobs keep running)')
        return 0

    def reconcile(self):
        """After a start: each running job's unit, and the result of those that ended meanwhile.
        A new boot (a WSL restart) lost every job that ran."""
        bid_path = os.path.join(self.state_dir, 'boot_id')
        last = open(bid_path).read().strip() if os.path.exists(bid_path) else None
        bid = boot_id()
        with open(bid_path, 'w') as f:
            f.write(bid)
        rebooted = last is not None and last != bid
        now, mono = time.time(), time.monotonic()
        for job in self.store.by_state('running'):
            active = self.unit_active(job['unit'])
            if active and not rebooted:
                left = (job['start'] or now) + job['timeout'] - now
                self.deadlines[job['id']] = mono + max(left, 0)
                continue
            if self.ended_files(job):
                continue  # tick() finishes it
            self.finish_lost(job, 'the machine restarted (WSL)' if rebooted else 'its unit is gone and it left no result', use_result=not rebooted)
        self.dirty = True

    # ------------------------------------------------------------ units

    def unit_name(self, job_id, attempt):
        return f'{self.prefix}-{job_id}-{attempt}.service'

    def unit_active(self, unit):
        if not unit:
            return False
        r = subprocess.run(['systemctl', '--user', 'show', unit, '-p', 'ActiveState', '--value'], capture_output=True, text=True)
        return r.stdout.strip() in ('active', 'activating', 'deactivating', 'reloading')

    def unit_cgroup(self, unit):
        r = subprocess.run(['systemctl', '--user', 'show', unit, '-p', 'ControlGroup', '--value'], capture_output=True, text=True)
        cg = r.stdout.strip()
        return f'/sys/fs/cgroup{cg}' if cg else None

    def start_unit(self, job, attempt):
        unit = self.unit_name(job['id'], attempt)
        grace = int(self.cfg['stop_grace_seconds'])
        py = sys.executable or '/usr/bin/python3'
        env_props = []
        for name in ('RUNQ_WINDOWS', 'RUNQ_SOCKET', 'RUNQ_STATE_DIR', 'RUNQ_RUNS_DIR', 'E2E_LOCK_DIR', 'RUNQ_UNIT_PREFIX', 'RUNQ_SLICE', 'RUNQ_CONFIG'):
            if os.environ.get(name):
                env_props += ['-E', f'{name}={os.environ[name]}']
        cmd = [
            'systemd-run',
            '--user',
            '--quiet',
            f'--unit={unit}',
            f'--slice={self.slice}',
            '-p',
            'OOMPolicy=continue',
            '-p',
            'OOMScoreAdjust=1000',
            '-p',
            'KillMode=control-group',
            '-p',
            f'TimeoutStopSec={grace}',
            '-p',
            'CollectMode=inactive-or-failed',
            '-p',
            f'RuntimeMaxSec={int(job["timeout"]) + 120}',  # systemd's stop when no daemon runs; the daemon's comes first
            '-p',
            f'ExecStopPost={py} -I {self.runq} _cleanup {job["dir"]}',
            f'--working-directory={job["dir"]}',
            *env_props,
            '--',
            py,
            '-I',
            self.runq,
            '_shim',
            job['dir'],
        ]
        r = subprocess.run(cmd, capture_output=True, text=True)
        if r.returncode:
            raise RuntimeError(f'systemd-run failed: {r.stderr.strip()}')
        return unit

    def stop_unit(self, unit):
        subprocess.run(['systemctl', '--user', 'stop', '--no-block', unit], capture_output=True)

    # ------------------------------------------------------------ connections

    def accept(self):
        try:
            sock, _ = self.server.accept()
        except OSError:
            return
        sock.setblocking(True)
        sock.settimeout(5)
        conn = Conn(sock)
        self.sel.register(sock, selectors.EVENT_READ, conn)

    def drop(self, conn):
        conn.closed = True
        with contextlib.suppress(Exception):
            self.sel.unregister(conn.sock)
        with contextlib.suppress(OSError):
            conn.sock.close()

    def readable(self, conn):
        try:
            data = conn.sock.recv(65536)
        except (OSError, socket.timeout):
            data = b''
        if not data:
            self.drop(conn)
            return
        conn.buf += data
        while b'\n' in conn.buf:
            line, conn.buf = conn.buf.split(b'\n', 1)
            try:
                req = json.loads(line)
                self.handle(conn, req)
            except Exception as e:
                log('request: ' + traceback.format_exc())
                conn.send({'ok': False, 'code': 2, 'error': f'{type(e).__name__}: {e}'})

    def handle(self, conn, req):
        op = req.get('op')
        if op == 'ping':
            conn.send({'ok': True, 'version': self.version, 'pid': os.getpid()})
        elif op == 'submit':
            self.submit(conn, req)
        elif op == 'wait':
            self.wait(conn, req['id'])
        elif op == 'cancel':
            conn.send(self.cancel(req['id'], by=req.get('by')))
        elif op == 'show':
            job = self.store.get(req['id'])
            conn.send({'ok': bool(job), 'job': self.describe(job) if job else None, 'error': None if job else 'no such job'})
        elif op == 'status':
            conn.send({'ok': True, 'status': self.status(req.get('owner'))})
        elif op == 'history':
            jobs = self.store.history(req.get('owner'), float(req.get('since') or 0), int(req.get('limit') or 50))
            conn.send({'ok': True, 'jobs': [self.describe(j) for j in jobs]})
        elif op == 'hold':
            conn.send(self.hold(req))
        elif op == 'release':
            conn.send(self.release(req))
        elif op == 'phase':
            self.phase(conn, req)
        else:
            conn.send({'ok': False, 'code': 2, 'error': f'unknown op {op!r}'})

    # ------------------------------------------------------------ submit

    def refuse(self, conn, why):
        conn.send({'ok': False, 'code': EXIT_REFUSED, 'error': why})

    def slot_hours(self, job):
        if job.get('expect'):
            return job['expect'] / 3600
        median = self.store.median_duration(job['label'])
        return (median if median else job['timeout']) / 3600

    def submit(self, conn, req):
        cfg = self.cfg
        level = req.get('level') or cfg['default_level']
        if level not in cfg['levels']:
            return self.refuse(conn, f'unknown level {level!r} ({", ".join(cfg["levels"])})')
        kind = req.get('kind') or 'generic'
        if kind not in cfg['kinds']:
            return self.refuse(conn, f'unknown kind {kind!r} ({", ".join(cfg["kinds"])})')
        try:
            needs = dict(config.kind_needs(cfg, kind), **config.parse_needs(req.get('needs') or ''))
        except ValueError as e:
            return self.refuse(conn, str(e))
        owner = req.get('owner')
        if not owner:
            return self.refuse(conn, 'no owner (--owner or RUNQ_OWNER)')
        argv = req.get('argv') or []
        if not argv:
            return self.refuse(conn, 'no command')
        k = cfg['kinds'][kind]
        timeout = float(req.get('timeout') or k.get('timeout', 60) * 60)
        if timeout > cfg['max_timeout_minutes'] * 60:
            return self.refuse(conn, f'--timeout is at most {cfg["max_timeout_minutes"]} min')
        if (needs.get('windows') or needs.get('perf')) and winenv.BACKGROUND in ' '.join(argv):
            return self.refuse(conn, f'{winenv.BACKGROUND} is not allowed in Windows or perf runs: use --no-focus (it costs about 25% of the frame rate)')
        free = shutil.disk_usage(self.runs_dir).free / 1e9
        if free < cfg['min_free_gb']:
            return self.refuse(conn, f'{free:.1f} GB free under {self.runs_dir}: runq takes no jobs below {cfg["min_free_gb"]} GB')
        mine = [j for j in self.store.by_state('queued', 'running') if j['owner'] == owner]
        queued = [j for j in mine if j['state'] == 'queued']
        if len(queued) >= cfg['caps']['queued_per_owner']:
            return self.refuse(conn, f'owner {owner} has {len(queued)} jobs queued (cap {cfg["caps"]["queued_per_owner"]})')
        label = req.get('label') or ' '.join(os.path.basename(a) if i == 0 else a for i, a in enumerate(argv[:3]))
        job_id = self.store.new_id()
        job = {
            'id': job_id,
            'owner': owner,
            'level': level,
            'label': label,
            'kind': kind,
            'needs': needs,
            'timeout': timeout,
            'expect': float(req['expect']) if req.get('expect') else None,
            'cwd': req.get('cwd') or '/',
            'argv': list(argv),
            'after': req.get('after') or [],
            'after_ok': 1 if req.get('after_ok') else 0,
            'heartbeat': float(req['heartbeat']) if req.get('heartbeat') else None,
            'retry_on_lost': 1 if req.get('retry_on_lost') else 0,
            'keep_home': 1 if req.get('keep_home') else 0,
            'budget_ok': req.get('budget_ok'),
        }
        if req.get('monitor') is not None:
            try:
                monitor = int(req['monitor'])
            except (TypeError, ValueError):
                return self.refuse(conn, f'--monitor {req["monitor"]}: not a monitor number')
            if not needs.get('windows') or monitor < 1:
                return self.refuse(conn, '--monitor is for Windows jobs, a monitor number from 1')
            job['monitor'] = monitor
        if needs.get('windows') or needs.get('perf'):
            hours = sum(self.slot_hours(j) for j in mine if j['needs'].get('windows') or j['needs'].get('perf'))
            this = self.slot_hours(job)
            limit = cfg['caps']['slot_hours_per_owner']
            if hours + this > limit and not job['budget_ok']:
                return self.refuse(
                    conn,
                    f'owner {owner}: {len(mine) + 1} job(s) with about {hours + this:.1f} h of the Windows or perf slot; cap {limit:g} h. '
                    "Ask the user, then pass --budget-ok 'REASON'",
                )
        for dep in job['after']:
            if not self.store.get(dep):
                return self.refuse(conn, f'--after {dep}: no such job')
        job_dir = os.path.join(self.runs_dir, job_id)
        os.makedirs(os.path.join(job_dir, 'out'), exist_ok=True)
        if req.get('script'):
            dest = os.path.join(job_dir, 'cmd')
            with open(dest, 'w') as f:
                f.write(req['script'])
            os.chmod(dest, 0o755)
            job['argv'] = [dest] + job['argv'][1:] if req.get('script_replaces') else job['argv']
        else:
            with open(os.path.join(job_dir, 'cmd'), 'w') as f:
                f.write(' '.join(json.dumps(a) if any(c in a for c in ' "\'$\\') else a for a in job['argv']) + '\n')
        allow = cfg['env_allow']
        env = winenv.filter_env(req.get('env') or {}, allow, req.get('env_names') or [])
        now = time.time()
        job.update(dir=job_dir, submit=now, ord=now, state='queued')
        shim.write_json(os.path.join(job_dir, 'job.json'), dict(job, caller_env=env), private=True)
        self.store.insert({k: v for k, v in job.items()})
        if level in cfg['logged_levels']:
            line = f'{time.strftime("%Y-%m-%d %H:%M:%S")} {job_id} level {level} owner {owner}: {label}\n'
            with open(os.path.join(self.state_dir, 'levels.log'), 'a') as f:
                f.write(line)
            log(f'level {level} used: {line.strip()}')
        if job['budget_ok']:
            with open(os.path.join(self.state_dir, 'levels.log'), 'a') as f:
                f.write(f'{time.strftime("%Y-%m-%d %H:%M:%S")} {job_id} budget-ok owner {owner}: {job["budget_ok"]}\n')
        log(f'{job_id} queued: {owner} {level} {kind} {label!r}')
        if job.get('monitor'):
            log(f'{job_id}: on monitor {job["monitor"]} (--monitor), not win_monitor {cfg["win_monitor"]}')
        conn.send({'ok': True, 'id': job_id, 'dir': job_dir, 'out': os.path.join(job_dir, 'out'), 'log': os.path.join(job_dir, 'out.log')})
        if req.get('wait'):
            self.waiters.setdefault(job_id, []).append(conn)
        self.dirty = True

    # ------------------------------------------------------------ wait, cancel, show

    def end_event(self, job):
        return {'event': 'end', 'id': job['id'], 'exit': job['exit'], 'reason': job['reason'], 'state': job['state'], 'noisy': bool(job['noisy'])}

    def wait(self, conn, job_id):
        job = self.store.get(job_id)
        if not job:
            conn.send({'ok': False, 'code': 2, 'error': f'no job {job_id}'})
            return
        conn.send({'ok': True, 'id': job_id, 'dir': job['dir'], 'state': job['state']})
        if job['state'] in TERMINAL:
            conn.send(self.end_event(job))
            return
        if job['state'] == 'running':
            conn.send({'event': 'started', 'id': job_id, 'lanes': job['lanes'] or []})
        self.waiters.setdefault(job_id, []).append(conn)

    def notify(self, job_id, event):
        for conn in self.waiters.get(job_id, []):
            conn.send(event)
        if event.get('event') == 'end':
            for conn in self.waiters.pop(job_id, []):
                pass

    def cancel(self, job_id, reason='cancelled', code=EXIT_KILLED, by=None):
        """Dequeue or stop JOB_ID. BY: who asked ({owner, pid, cwd, parent} from `runq cancel`),
        kept in the job's cancelled_by."""
        job = self.store.get(job_id)
        if not job:
            return {'ok': False, 'code': 2, 'error': f'no job {job_id}'}
        if job['state'] in ('queued', 'running') and not job.get('cancelled_by'):  # the first asker stopped it
            by = dict(by) if isinstance(by, dict) else {}
            by['at'] = time.time()
            self.store.update(job_id, cancelled_by=by)
            log(f'{job_id}: cancel asked by {store.cancel_text(by)}')
        if job['state'] == 'queued':
            self.store.update(job_id, state='cancelled', end=time.time(), exit=code, reason=reason)
            self.forget(job_id)
            self.notify(job_id, self.end_event(self.store.get(job_id)))
            self.dirty = True
            return {'ok': True, 'state': 'cancelled'}
        if job['state'] == 'running':
            self.store.update(job_id, reason=reason, exit=code)
            self.stop_unit(job['unit'])
            log(f'{job_id}: stopping ({reason})')
            return {'ok': True, 'state': 'stopping'}
        return {'ok': True, 'state': job['state']}

    def describe(self, job):
        d = {
            k: job.get(k)
            for k in (
                'id',
                'owner',
                'level',
                'label',
                'kind',
                'needs',
                'timeout',
                'state',
                'submit',
                'start',
                'end',
                'exit',
                'reason',
                'lanes',
                'noisy',
                'dir',
                'cwd',
                'argv',
                'unit',
                'attempt',
                'phase',
                'after',
                'cancelled_by',
                'monitor',
            )
        }
        d['waits'] = self.reasons.get(job['id'])
        start = self.starts.get(job['id'])
        d['starts_by'] = None if start is None or start == math.inf else start
        d['warnings'] = self.warnings.get(job['id'], [])
        return d

    # ------------------------------------------------------------ holds for the user

    def holds_path(self):
        return os.path.join(self.state_dir, 'holds.json')

    def holds(self):
        """{resource: {until, by, reason, since}} of the holds not expired."""
        now = time.time()
        data = shim.read_json(self.holds_path(), {}) or {}
        return {k: v for k, v in data.items() if v.get('until', 0) > now}

    def hold(self, req):
        if req.get('resource') != 'windows':
            return {'ok': False, 'code': 2, 'error': 'only the Windows slot can be held (runq hold windows)'}
        until = time.time() + float(req.get('seconds') or 3 * 3600)
        data = self.holds()
        data['windows'] = {'until': until, 'by': req.get('by') or '?', 'reason': req.get('reason') or 'the user plays', 'since': time.time()}
        shim.write_json(self.holds_path(), data)
        log(f'Windows slot held for the user until {time.strftime("%H:%M", time.localtime(until))} by {req.get("by")}')
        self.dirty = True
        return {'ok': True, 'until': until}

    def release(self, req):
        data = self.holds()
        gone = data.pop(req.get('resource') or 'windows', None)
        shim.write_json(self.holds_path(), data)
        if gone:
            log(f'Windows slot released by {req.get("by")}')
        self.dirty = True
        return {'ok': True, 'released': bool(gone)}

    # ------------------------------------------------------------ phases

    def phase(self, conn, req):
        job_id = req.get('id')
        job = self.store.get(job_id)
        if not job or job['state'] != 'running':
            conn.send({'ok': False, 'code': 2, 'error': f'job {job_id} is not running'})
            return
        try:
            needs = dict(config.kind_needs(self.cfg, req['kind'])) if req.get('kind') else {}
            needs.update(config.parse_needs(req.get('needs') or ''))
        except (KeyError, ValueError) as e:
            conn.send({'ok': False, 'code': 2, 'error': f'bad phase: {e}'})
            return
        token = req.get('token')
        ph = job['phase'] or {}
        if ph.get('token') == token and ph.get('state') == 'held':
            conn.send({'ok': True, 'env': self.phase_env(job)})
            return
        self.phase_waiters[job_id] = conn
        if ph.get('token') == token and ph.get('state') in ('waiting', 'granting'):
            return  # a reconnect: the reply comes when it holds
        # Release everything the job holds, then queue the request with its original place.
        now = time.time()
        self.store.hold_end(job_id, now)
        seq = (job['phase_seq'] or 0) + 1
        self.write_grant(job, {}, [], seq)
        self.store.update(
            job_id, needs={}, lanes=[], phase={'needs': needs, 'token': token, 'state': 'waiting', 'kind': req.get('kind')}, phase_seq=seq, boost=0
        )
        self.signal_shim(job)
        log(f'{job_id}: phase {req.get("kind") or req.get("needs")} requested; holds released')
        self.dirty = True

    def phase_env(self, job):
        lanes = job['lanes'] or []
        needs = job['needs'] or {}
        env = {'RUNQ_LANES': ','.join(str(x) for x in lanes)}
        if needs.get('players'):
            env['E2E_MEMORY_GB'] = f'{float(needs.get("mem", 0)):g}'
            env['E2E_MAX_PLAYERS'] = str(int(needs['players']))
        if job.get('noisy'):
            env['RUNQ_NOISY'] = '1'
        if needs.get('windows') and self.win_temp():
            _, stage, home = winenv.job_paths(self.win_temp(), job['id'])
            caller = shim.read_json(os.path.join(job['dir'], 'env.json'), {}) or {}
            env.update(ONI_WIN_STAGE=stage, ONI_RUN_HOME=caller.get('ONI_RUN_HOME') or home, ONI_WIN_MONITOR=str(winenv.job_monitor(job, self.cfg)))
            env['WSLENV'] = winenv.wslenv_add(caller.get('WSLENV'), ['ONI_HOST_NO_DIALOG', 'RUNQ_JOB', 'ONI_RUN_HOME', 'ONI_WIN_STAGE', 'ONI_WIN_MONITOR'])
        return env

    def signal_shim(self, job):
        info = shim.read_json(os.path.join(job['dir'], 'shim.json'), {}) or {}
        pid = info.get('pid')
        if pid and legacy.process_start(pid) == info.get('start'):
            with contextlib.suppress(OSError):
                os.kill(pid, signal.SIGUSR2)

    # ------------------------------------------------------------ grants

    def win_temp(self):
        return self.worker.win_temp

    def write_grant(self, job, needs, lanes, seq, attempt=None):
        grant = {
            'seq': seq,
            'needs': needs,
            'lanes': list(lanes),
            'lock_dir': self.lock_dir,
            'bridge': bool(self.cfg.get('legacy_bridge', True)),
            'daemon_pid': os.getpid(),
            'lane_locks': self.cfg['kinds'].get(job['kind'], {}).get('lane_locks', 'shim'),
            'attempt': attempt,
        }
        if needs.get('windows') and self.win_temp():
            _, _, home = winenv.job_paths(self.win_temp(), job['id'])
            env = shim.read_json(os.path.join(job['dir'], 'env.json'), {}) or {}
            run_home = env.get('ONI_RUN_HOME', home)
            with contextlib.suppress(ValueError):
                grant['windows_home'] = winenv.wsl_path(run_home)
        shim.write_json(os.path.join(job['dir'], 'grant.json'), grant)
        return grant

    def mark_windows(self, job):
        path = os.path.join(job['dir'], 'job.json')
        data = shim.read_json(path, {}) or {}
        data['windows_used'] = True
        data['win_temp'] = self.win_temp()
        shim.write_json(path, data, private=True)

    def grant(self, job, g):
        """Starts a queued job, or answers a phase request, with grant G."""
        now = time.time()
        needs = job['needs'] if not job['phase'] else job['phase']['needs']
        if job['state'] == 'running':  # a phase
            seq = (job['phase_seq'] or 0) + 1
            if needs.get('windows'):
                self.mark_windows(job)
            self.write_grant(job, needs, g.lanes, seq)
            ph = dict(job['phase'], state='granting', seq=seq)
            self.store.update(job['id'], needs=needs, lanes=list(g.lanes), phase=ph, phase_seq=seq, noisy=1 if (g.noisy or job['noisy']) else 0)
            self.signal_shim(job)
            log(f'{job["id"]}: phase granted {needs} lanes {list(g.lanes)}')
            return
        attempt = (job['attempt'] or 0) + 1
        caller_env = (shim.read_json(os.path.join(job['dir'], 'job.json'), {}) or {}).get('caller_env', {})
        jobd = dict(job, needs=needs)
        env = winenv.job_env(caller_env, jobd, {'lanes': list(g.lanes), 'needs': needs}, self.cfg, self.win_temp())
        # Windows processes the job starts go through a session's interop socket, not init's
        # (winenv: init's starts them with PreferSystem32Images, and DLLs beside them lose).
        interop = self.worker.interop
        if interop and os.path.exists(interop):
            env['WSL_INTEROP'] = interop
        # Commands inside the job (runq phase, a nested runq run) reach this daemon.
        env['RUNQ_SOCKET'] = config.socket_path()
        for name in ('RUNQ_STATE_DIR', 'RUNQ_RUNS_DIR', 'RUNQ_CONFIG'):
            if os.environ.get(name):
                env[name] = os.environ[name]
        if g.noisy:
            env['RUNQ_NOISY'] = '1'
        shim.write_json(os.path.join(job['dir'], 'env.json'), env, private=True)
        if needs.get('windows'):
            self.mark_windows(job)
        self.write_grant(job, needs, g.lanes, 0, attempt)
        for name in ('result.json', 'cleanup.json', 'locks.json', 'shim.json'):
            with contextlib.suppress(FileNotFoundError):
                os.unlink(os.path.join(job['dir'], name))
        try:
            unit = self.start_unit(job, attempt)
        except Exception as e:
            log(f'{job["id"]}: {e}')
            self.store.update(job['id'], state='done', exit=EXIT_LOST, reason=f'could not start: {e}', end=now)
            self.notify(job['id'], self.end_event(self.store.get(job['id'])))
            return
        # cgroup=None: an earlier attempt's unit is gone, and check_idle looks this one's up.
        self.store.update(
            job['id'], state='running', start=now, lanes=list(g.lanes), attempt=attempt, unit=unit, cgroup=None, noisy=1 if g.noisy else 0, boost=0
        )
        self.store.hold_start(job['id'], needs, now)
        self.deadlines[job['id']] = time.monotonic() + job['timeout']
        self.idle.pop(job['id'], None)
        log(f'{job["id"]}: started as {unit}, lanes {list(g.lanes)}{" (noisy)" if g.noisy else ""}')
        self.notify(job['id'], {'event': 'started', 'id': job['id'], 'lanes': list(g.lanes), 'unit': unit, 'noisy': g.noisy})

    # ------------------------------------------------------------ ends

    def ended_files(self, job):
        return os.path.exists(os.path.join(job['dir'], 'cleanup.json'))

    def forget(self, job_id):
        """Drops what the daemon keeps in memory about a job that no longer runs or waits: a
        warning or a wait reason outlives its job otherwise, and `runq status` and `runq show`
        give it until the daemon restarts."""
        self.idle.pop(job_id, None)
        self.warnings.pop(job_id, None)
        self.reasons.pop(job_id, None)
        self.starts.pop(job_id, None)
        for key in [b for b in list(self.worker.boosted) if b[0] == job_id]:
            self.worker.boosted.discard(key)

    def finish(self, job):
        result = shim.read_json(os.path.join(job['dir'], 'result.json'), {}) or {}
        cleanup = shim.read_json(os.path.join(job['dir'], 'cleanup.json'), {}) or {}
        now = time.time()
        self.deadlines.pop(job['id'], None)
        self.forget(job['id'])
        if result.get('lost_race') and result.get('attempt') == job['attempt']:
            log(f'{job["id"]}: lost the race for {result["lost_race"]} to an old script; requeued ahead')
            self.store.hold_end(job['id'], now)
            self.store.update(job['id'], state='queued', boost=1, unit=None, lanes=[], start=None)
            self.dirty = True
            return
        if job['reason'] in ('timeout',):
            code = EXIT_TIMEOUT
        elif job['reason'] in ('cancelled', 'idle-held', 'heartbeat') or (job['reason'] or '').startswith(('self-deadlock', 'steam-contact', 'windows-rules')):
            code = EXIT_KILLED
        elif 'exit' in result:
            code = int(result['exit'])
        elif cleanup.get('exit_status') not in (None, ''):
            try:
                code = int(cleanup['exit_status'])
            except ValueError:
                code = 128 + int(getattr(signal, 'SIG' + cleanup['exit_status'], signal.SIGKILL))
        else:
            code = EXIT_LOST
        reason = job['reason']
        if not reason and not result:
            reason = f'the shim left no result (systemd: {cleanup.get("service_result") or "?"})'
        self.store.hold_end(job['id'], now)
        self.store.update(job['id'], state='done', end=now, exit=code, reason=reason, phase=None)
        job = self.store.get(job['id'])
        log(f'{job["id"]}: ended, exit {code}' + (f' ({reason})' if reason else ''))
        self.notify(job['id'], self.end_event(job))
        conn = self.phase_waiters.pop(job['id'], None)
        if conn:
            conn.send({'ok': False, 'code': code, 'error': 'the job ended'})
        self.dirty = True

    def finish_lost(self, job, why, use_result=True):
        """A job whose unit vanished without a cleanup (WSL restart): its cleanup runs here."""
        now = time.time()
        env = dict(os.environ, SERVICE_RESULT='lost')
        subprocess.run([sys.executable, '-I', self.runq, '_cleanup', job['dir']], env=env, capture_output=True, timeout=300)
        if use_result and os.path.exists(os.path.join(job['dir'], 'result.json')) and self.ended_files(job):
            self.finish(job)  # it ended with a result; only its cleanup was missing
            return
        self.store.hold_end(job['id'], now)
        self.deadlines.pop(job['id'], None)
        self.forget(job['id'])
        if job['retry_on_lost']:
            log(f'{job["id"]}: lost ({why}); requeued (--retry-on-lost)')
            first = (shim.read_json(os.path.join(job['dir'], 'job.json'), {}) or {}).get('needs', job['needs'])  # before any phase
            self.store.update(job['id'], state='queued', unit=None, lanes=[], start=None, phase=None, needs=first)
        else:
            log(f'{job["id"]}: lost ({why})')
            self.store.update(job['id'], state='lost', end=now, exit=EXIT_LOST, reason=why)
            self.notify(job['id'], self.end_event(self.store.get(job['id'])))
        self.dirty = True

    # ------------------------------------------------------------ the tick

    def tick(self):
        now, mono = time.time(), time.monotonic()
        running = self.store.by_state('running')
        for job in running:
            if self.ended_files(job):
                self.finish(job)
                continue
            if job['phase'] and job['phase'].get('state') == 'granting':
                locks = shim.read_json(os.path.join(job['dir'], 'locks.json'), {}) or {}
                if locks.get('seq') == job['phase'].get('seq'):
                    if locks.get('ok'):
                        self.store.hold_start(job['id'], job['needs'], now)
                        self.store.update(job['id'], phase=dict(job['phase'], state='held'))
                        conn = self.phase_waiters.pop(job['id'], None)
                        if conn:
                            conn.send({'ok': True, 'env': self.phase_env(self.store.get(job['id']))})
                    else:
                        log(f'{job["id"]}: phase lost the race for {locks.get("lost")}; requeued ahead')
                        self.store.update(job['id'], needs={}, lanes=[], phase=dict(job['phase'], state='waiting'), boost=1)
                        self.dirty = True
            deadline = self.deadlines.get(job['id'])
            if deadline is not None and mono >= deadline and job['reason'] != 'timeout':
                self.store.update(job['id'], reason='timeout', exit=EXIT_TIMEOUT)
                self.stop_unit(job['unit'])
                log(f'{job["id"]}: timeout after {job["timeout"] / 60:.0f} min; stopping')
            if job['heartbeat'] and job['reason'] is None:
                beat = os.path.join(job['dir'], 'beat')
                last = os.path.getmtime(beat) if os.path.exists(beat) else job['start']
                if now - last > job['heartbeat']:
                    self.store.update(job['id'], reason='heartbeat', exit=EXIT_KILLED)
                    self.stop_unit(job['unit'])
                    log(f'{job["id"]}: no heartbeat for {job["heartbeat"]:.0f} s; stopping')
        if mono - self.unit_checked > float(self.cfg['unit_check_seconds']):
            self.unit_checked = mono
            for job in self.store.by_state('running'):
                if not self.ended_files(job) and job['start'] and now - job['start'] > 20 and not self.unit_active(job['unit']):
                    time.sleep(0.5)
                    if not self.ended_files(job):
                        self.finish_lost(job, 'its unit ended without a cleanup')
            self.check_idle(mono)
        if mono - self.retention_at > 3600:
            self.retention_at = mono
            self.retention()
        if self.dirty or mono - self.scanned > float(self.cfg['scan_seconds']):
            self.schedule()

    def check_idle(self, mono):
        """Jobs that hold windows or perf but do nothing (§6.3)."""
        flag, stop = self.cfg['idle_flag_minutes'] * 60, self.cfg['idle_stop_minutes'] * 60
        pct = self.cfg['idle_cpu_percent']
        with self.worker.lock:
            games = list(self.worker.games)
        paths = []
        # A job's players run in scopes beside its unit (scripts/contain.sh, ONI_SCOPE): their
        # CPU is the job's, for the idle check and for what is busy outside runq.
        # Only scopes in the test slice: a process elsewhere that carries a job's id (a terminal's
        # session scope) is not the job's load.
        scopes = {job_id: [f'/sys/fs/cgroup{path}' for path in found if f'/{self.slice}/' in path] for job_id, found in cleanup.job_scope_paths().items()}
        for job in self.store.by_state('running'):
            if not job['cgroup'] and job['unit']:
                cg = self.unit_cgroup(job['unit'])
                if cg:
                    self.store.update(job['id'], cgroup=cg)
                    job['cgroup'] = cg
            mine = ([job['cgroup']] if job['cgroup'] else []) + scopes.get(job['id'], [])
            paths += mine
            needs = job['needs'] or {}
            if not (needs.get('windows') or needs.get('perf')):
                self.idle.pop(job['id'], None)  # a phase gave the slot back: its idle warning goes too
                if job['id'] in self.warnings:
                    self.warnings[job['id']] = [w for w in self.warnings[job['id']] if not w.startswith('idle')]
                continue
            env = shim.read_json(os.path.join(job['dir'], 'env.json'), {}) or {}
            has_game = any(m in g.get('cmdline', '') for g in games for m in winenv.run_home_matches(job['id'], env))
            usec = self.worker.cgroup_usec(mine)
            hist = self.idle.setdefault(job['id'], [])
            hist.append((mono, usec, has_game))
            hist[:] = [h for h in hist if mono - h[0] <= stop + 120]
            if len(hist) < 2:
                continue
            idle_since = None
            for i in range(len(hist) - 1, 0, -1):
                t1, u1, g1 = hist[i]
                t0, u0, _ = hist[i - 1]
                busy = (u1 - u0) / 1e6 / max(t1 - t0, 1) * 100
                if g1 or busy >= pct:
                    break
                idle_since = t0
            warns = [w for w in self.warnings.get(job['id'], []) if not w.startswith('idle')]
            if idle_since is not None:
                idle_for = mono - idle_since
                if idle_for >= stop:
                    self.store.update(job['id'], reason='idle-held', exit=EXIT_KILLED)
                    self.stop_unit(job['unit'])
                    log(f'{job["id"]}: holds {"windows" if needs.get("windows") else "perf"} but idle for {idle_for / 60:.0f} min; stopping')
                elif idle_for >= flag:
                    warns.append(
                        f'idle: holds the {"Windows" if needs.get("windows") else "perf"} slot with no game and no CPU for {idle_for / 60:.0f} min (stopped at {stop / 60:.0f})'
                    )
            self.warnings[job['id']] = warns
        with self.worker.lock:
            self.worker.cgroups = paths

    def retention(self):
        cfg = self.cfg
        now = time.time()
        live = {j['id'] for j in self.store.by_state('queued', 'running')}
        try:
            names = sorted(n for n in os.listdir(self.runs_dir) if n.startswith('j'))
        except OSError:
            return
        sizes = []
        for name in names:
            path = os.path.join(self.runs_dir, name)
            if name in live or os.path.exists(os.path.join(path, 'keep')):
                continue
            job = self.store.get(name)
            failed = job and job['exit'] not in (0, None)
            age = now - os.path.getmtime(path)
            limit = (cfg['retention_failed_days'] if failed else cfg['retention_days']) * 86400
            if age > limit:
                shutil.rmtree(path, ignore_errors=True)
                continue
            sizes.append((os.path.getmtime(path), path))
        total = 0
        for mtime, path in sorted(sizes, reverse=True):
            size = sum(os.path.getsize(os.path.join(dp, f)) for dp, _, fs in os.walk(path) for f in fs if not os.path.islink(os.path.join(dp, f)))
            total += size
            if total > cfg['retention_total_gb'] * 1e9:
                shutil.rmtree(path, ignore_errors=True)

    # ------------------------------------------------------------ scheduling

    def schedule(self):
        self.dirty = False
        self.scanned = time.monotonic()
        now = time.time()
        cfg = self.cfg
        rows = self.store.by_state('queued', 'running')
        running_rows = [j for j in rows if j['state'] == 'running']
        runq_lanes = {lane for j in running_rows for lane in (j['lanes'] or [])}
        shims = []
        for j in running_rows:
            info = shim.read_json(os.path.join(j['dir'], 'shim.json'), {}) or {}
            if info.get('pid'):
                shims.append(info['pid'])
        ext, lanes_free = legacy.scan(cfg, self.lock_dir, self.prefix, os.getpid(), runq_lanes, shims=shims)
        # A wrapped script that takes a legacy claim its own job's shim holds waits forever.
        for job_id, name in legacy.self_waiters(self.lock_dir, self.prefix):
            j = next((r for r in running_rows if r['id'] == job_id), None)
            if j and j['reason'] is None:
                why = f'self-deadlock: a process of the job waits for {name}, which runq already holds for it (drop the script\'s own claim)'
                self.store.update(job_id, reason=why, exit=EXIT_KILLED)
                self.stop_unit(j['unit'])
                log(f'{job_id}: {why}; stopping')
        why = list(ext.why)
        with self.worker.lock:
            games, games_at, ext_cpu = list(self.worker.games), self.worker.games_at, self.worker.ext_cpu
        wants_windows = any((j['needs'] or {}).get('windows') or ((j['phase'] or {}).get('needs') or {}).get('windows') for j in rows)
        self.windows_relevant = wants_windows
        self.windows_running = any((j['needs'] or {}).get('windows') for j in running_rows)
        live_ids = {j['id'] for j in running_rows}
        in_oni = False
        background = []
        if self.windows is None:
            if wants_windows:
                ext.windows = True
                why.append('no Windows backend here (not WSL, or interop is off)')
        else:
            for g in games:
                cmd = g.get('cmdline', '')
                if '\\oni-runq\\j' in cmd:
                    owner_id = cmd.split('\\oni-runq\\', 1)[1].split('\\', 1)[0]
                    # Only a job of this daemon's own that has ended: another daemon's running
                    # job (a test daemon's, during check.sh, beside the real one) is not ours to
                    # end. Before, a test daemon killed the real daemon's running test games.
                    if owner_id not in live_ids and self.store.get(owner_id) is not None:
                        ext.windows = True
                        why.append(f'game pid {g.get("pid")} of ended job {owner_id} (being killed)')
                        self.kill_leftover(owner_id)
                elif winenv.background_game(cmd, cfg['background_game_paths']):
                    background.append(f'pid {g.get("pid")} ({g.get("name")})')
                elif winenv.legacy_test_game(cmd):
                    ext.windows = True
                    why.append(f'a test game outside runq, pid {g.get("pid")} ({g.get("name")})')
                    ext.procs += ((g.get('pid'), f'Windows: {cmd}'),)
            interop = self.worker.interop
            if wants_windows and not (interop and os.path.exists(interop)):
                ext.windows = True
                why.append(
                    'no WSL session interop socket that starts Windows processes without PreferSystem32Images (being checked; a WSL terminal provides one)'
                )
            # 90 s: the worker lists the games every 30 s while a job wants the slot.
            if wants_windows and now - games_at > 90:
                ext.windows = True
                why.append('the Windows side is being checked')
                self.worker.want_windows.set()
            # A job's own games (run from, or naming, its stage or run home): its cleanup kills
            # them by pid and start time too, and they are never the user's.
            attributed = set()
            own = {}
            for j in running_rows:
                if not (j['needs'] or {}).get('windows') or not j['start']:
                    continue
                path = os.path.join(j['dir'], 'games.json')
                known = shim.read_json(path, []) or []
                jenv = shim.read_json(os.path.join(j['dir'], 'env.json'), {}) or {}
                own[j['id']] = winenv.attribute(games, winenv.run_home_matches(j['id'], jenv), cfg['background_game_paths'])
                new = [g for g in own[j['id']] if (g['pid'], g['created']) not in {(k['pid'], k['created']) for k in known}]
                if new:
                    shim.write_json(path, known + new)
                    log(f'{j["id"]}: its game(s) {", ".join(str(g["pid"]) for g in new)}, killed with it when it ends')
                attributed |= {g['pid'] for g in known + new}
            in_oni = winenv.user_playing(games, attributed)
            self.user_in_oni = in_oni
            # A test game must never reach the user's Steam: a game of a runq Windows job that
            # Steam tracks as ONI's (its gameprocess_log.txt) stops the job. Test games outside
            # runq that Steam tracks are named under OUTSIDE RUNQ.
            tracked = winenv.read_steam_tracked() or set()
            for j in running_rows:
                if not (j['needs'] or {}).get('windows') or j['reason']:
                    continue
                mine = {g['pid'] for g in own.get(j['id'], [])}
                hit = sorted(p for p in tracked & mine if p)
                if hit:
                    reason = f'steam-contact: Steam tracks its game (pid {", ".join(map(str, hit))}) as ONI running: a test game reached the user\'s Steam'
                    self.store.update(j['id'], reason=reason, exit=EXIT_KILLED)
                    self.stop_unit(j['unit'])
                    log(f'{j["id"]}: {reason}; stopping')
            for g in games:
                if (
                    g.get('pid') in tracked
                    and winenv.test_game(g.get('cmdline', ''))
                    and not winenv.background_game(g.get('cmdline', ''), cfg['background_game_paths'])
                ):
                    why.append(f'Steam tracks test game pid {g["pid"]} ({g.get("name")}) as ONI running')
            # The Windows rules, enforced: a job's own game without --no-focus (ours), off the
            # test monitor, or with the background flag is killed at once (by pid, it is the
            # job's), and the job stopped with the reason.
            for j in running_rows:
                if not (j['needs'] or {}).get('windows'):
                    continue
                broken = winenv.rule_breaks(own.get(j['id'], []), winenv.job_monitor(j, cfg))
                keep = [w for w in self.warnings.get(j['id'], []) if w.startswith('idle')]
                self.warnings[j['id']] = keep + broken
                if broken and not (j['reason'] or '').startswith('windows-rules'):
                    reason = 'windows-rules: ' + '; '.join(broken)
                    self.store.update(j['id'], reason=reason, exit=EXIT_KILLED)
                    self.stop_unit(j['unit'])
                    log(f'{j["id"]}: {reason}; stopping')
                    for g in own.get(j['id'], []):
                        threading.Thread(target=self.windows.kill_pid, args=(g['pid'], g['created']), daemon=True).start()
            with self.worker.lock:
                # Every game a Windows job runs gets power throttling off (a throttled test game
                # runs many times slower); a perf job's also the High priority class.
                boosts = winenv.boost_targets(
                    [
                        dict(
                            j,
                            env=shim.read_json(os.path.join(j['dir'], 'env.json'), {}) or {},
                            games=shim.read_json(os.path.join(j['dir'], 'games.json'), []) or [],
                        )
                        for j in running_rows
                    ],
                    cfg,
                )
                self.worker.boost_matches = boosts
        ext.why = tuple(dict.fromkeys(why))
        self.external, self.lanes_free = ext, lanes_free
        mono = time.monotonic()
        srunning, squeued = [], []
        for j in running_rows:
            end = now + max(self.deadlines.get(j['id'], mono + j['timeout']) - mono, 0)
            srunning.append(sched.Running(j['id'], j['owner'], j['level'], j['needs'] or {}, end, tuple(j['lanes'] or ())))
            ph = j['phase'] or {}
            if ph.get('state') == 'waiting':
                squeued.append(
                    sched.Job(
                        j['id'],
                        j['owner'],
                        j['level'],
                        j['ord'],
                        ph['needs'],
                        max(self.deadlines.get(j['id'], mono) - mono, 60),
                        boost=bool(j['boost']),
                        quiet_since=j['quiet_since'],
                        phase=True,
                    )
                )
        for j in rows:
            if j['state'] != 'queued':
                continue
            blocked = self.after_blocked(j)
            if blocked:
                self.reasons[j['id']] = blocked
                if blocked.startswith('cancelled'):
                    self.store.update(j['id'], state='cancelled', end=now, exit=EXIT_KILLED, reason=blocked)
                    self.forget(j['id'])
                    self.notify(j['id'], self.end_event(self.store.get(j['id'])))
                continue
            squeued.append(
                sched.Job(j['id'], j['owner'], j['level'], j['ord'], j['needs'] or {}, j['timeout'], boost=bool(j['boost']), quiet_since=j['quiet_since'])
            )
        state = sched.State(
            now=now,
            cfg=cfg,
            running=srunning,
            queued=squeued,
            lanes_free=lanes_free,
            external=ext,
            service=self.store.service(now),
            ext_cpu=ext_cpu,
            user_in_oni=in_oni,
            windows_hold=self.hold_text(),
            background=('a game of another tool runs: ' + ', '.join(background)) if background else None,
        )
        p = sched.plan(state)
        if not running_rows and not p.grants and p.outside_only:
            since = self.stall['since'] if self.stall else now
            self.stall = {'since': since, 'jobs': list(p.outside_only)}
        else:
            self.stall = None
        for jid, t in p.quiet_started.items():
            self.store.update(jid, quiet_since=t)
        for jid in p.quiet_ended:
            self.store.update(jid, quiet_since=None)
        self.reasons.update(p.reasons)
        self.starts = p.starts
        self.order = p.order
        by_id = {j['id']: j for j in rows}
        for g in p.grants:
            job = by_id[g.id]
            self.reasons.pop(g.id, None)
            self.grant(self.store.get(g.id) if job['state'] == 'running' else job, g)
        if p.drain:
            self.wanted_written = legacy.write_wanted(self.lock_dir, os.getpid()) or self.wanted_written
        elif self.wanted_written:
            legacy.clear_wanted(self.lock_dir, os.getpid())
            self.wanted_written = False
        if p.grants:
            self.dirty = True

    def hold_text(self):
        h = self.holds().get('windows')
        if not h:
            return None
        return f'{h["reason"]}, until {time.strftime("%H:%M", time.localtime(h["until"]))} (runq release windows)'

    def after_blocked(self, job):
        for dep in job['after'] or []:
            d = self.store.get(dep)
            if d is None:
                continue
            if d['state'] not in TERMINAL:
                return f'waits for {dep} to end (--after)'
            if job['after_ok'] and d['exit'] != 0:
                return f'cancelled: {dep} failed (exit {d["exit"]}) and --after-ok was given'
        return None

    def kill_leftover(self, job_id):
        """A game of a job that is not running any more: runq started it, so it may kill it, by
        its job folder only."""
        if not self.windows or job_id in getattr(self, '_killing', set()):
            return
        self._killing = getattr(self, '_killing', set()) | {job_id}

        def kill():
            try:
                out = self.windows.kill(winenv.job_match(job_id))
                log(f'leftover game of {job_id}: {out.strip() or "nothing to kill"}')
            finally:
                self._killing.discard(job_id)
                self.worker.want_windows.set()

        threading.Thread(target=kill, daemon=True).start()

    # ------------------------------------------------------------ status

    def status(self, owner=None):
        now = time.time()
        rows = self.store.by_state('queued', 'running')
        c = self.cfg['capacity']
        running = [self.describe(j) for j in rows if j['state'] == 'running']
        order = {jid: i for i, jid in enumerate(self.order)}
        queued = sorted(
            (self.describe(j) for j in rows if j['state'] == 'queued' or (j['phase'] or {}).get('state') == 'waiting'), key=lambda d: order.get(d['id'], 1e9)
        )
        for d in queued:
            job = next(j for j in rows if j['id'] == d['id'])
            bound = self.cfg['due_minutes'].get(job['level'], 0) * 60
            d['due_at'] = job['ord'] + bound
        used = {'lanes': sum(len(j['lanes'] or []) for j in rows if j['state'] == 'running')}
        for r in ('mem', 'cpu', 'players'):
            used[r] = sum(float((j['needs'] or {}).get(r, 0) or 0) for j in rows if j['state'] == 'running')
        holds = {}
        for (o, level), hours in self.store.service(now).items():
            holds[o] = holds.get(o, 0.0) + hours
        if owner:
            running = [d for d in running if d['owner'] == owner]
            queued = [d for d in queued if d['owner'] == owner]
        ext = self.external
        stall = None
        minutes = float(self.cfg.get('outside_stall_minutes', 10))
        if self.stall and now - self.stall['since'] >= minutes * 60:
            stall = dict(self.stall, external=list(ext.why), procs=[list(p) for p in ext.procs])
        return {
            'version': self.version,
            'stall': stall,
            'pid': os.getpid(),
            'now': now,
            'machine': {
                'windows': 'busy' if any((j['needs'] or {}).get('windows') for j in rows if j['state'] == 'running') or ext.windows else 'free',
                'perf': 'busy' if any((j['needs'] or {}).get('perf') for j in rows if j['state'] == 'running') or ext.perf else 'free',
                'lanes_used': used['lanes'],
                'lanes_free': len(self.lanes_free),
                'mem_used': used['mem'] + ext.mem,
                'mem_cap': c['mem_gb'],
                'cpu_used': used['cpu'] + ext.cpu,
                'cpu_cap': c['cpu'],
                'players_used': used['players'] + ext.players,
                'players_cap': c['players'],
                'ext_cpu': self.worker.ext_cpu,
                'interop': self.worker.interop,
                'user_in_oni': self.user_in_oni,
            },
            'running': running,
            'queued': queued,
            'external': list(ext.why),
            'holds': self.holds(),
            'warnings': {j['id']: self.warnings[j['id']] for j in running if self.warnings.get(j['id'])},
            'owners': holds,
        }


def main():
    d = Daemon()
    return d.serve()
