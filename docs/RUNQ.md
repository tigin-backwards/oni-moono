# runq: running jobs on the shared test machine

runq is the run broker of the shared WSL test machine. One daemon, `runqd`, owns the machine's
shared resources: the Windows game slot, the perf slot, e2e lanes, the players' memory and CPU.
Agents hand it their commands with `scripts/runq`. For each one, runq:

- Queues it, and starts it when all of its resources are free.
- Isolates it.
- Stops it by its systemd unit when it ends, times out or idles.
- Wakes the caller when it ends.

This page is how to use what is built (phase 1 of the design). The design, with the reasons
behind each rule, is [research/runq-design.md](research/runq-design.md).

## Running a job

```sh
scripts/runq run --kind KIND [--level LEVEL] [--timeout DUR] -- CMD [ARG...]
```

`runq run` prints the job id, its output folder and its log on stderr, streams the job's output
(stdout and stderr together), and exits with the command's exit code. A caller whose shell dies
can `runq wait ID` later: stopping `runq run` does not cancel the job unless it was given
`--cancel-on-detach`. `runq submit` queues and prints the id at once.

| Command | What it does |
|---|---|
| `runq run [OPTIONS] -- CMD` | queue, wait, stream the output, exit with the command's code |
| `runq submit [OPTIONS] -- CMD` | queue, print the job id |
| `runq wait ID...` | wait for each; exit with the first failure's code |
| `runq cancel ID` | dequeue, or stop a running job (SIGTERM, SIGKILL after 30 s); the job records who canceled it |
| `runq status [--json] [--owner X]` | what runs, what waits and why, what runs outside runq, warnings |
| `runq show ID`, `runq log ID [-f]`, `runq history` | one job's record, its output, past jobs |
| `runq phase --kind K` | inside a job: give back what it holds, then wait for K's resources |
| `runq beat` | inside a job: a heartbeat, for `--heartbeat DUR` |
| `runq hold windows [--for DUR]`, `runq release windows` | keep the Windows slot for the user (default 3 h) |
| `runq ping`, `runq install`, `runq doctor` | start the daemon when it is down; install it; check it |

Exit codes:

- The command's own.
- 124: timeout.
- 137: canceled, idle-held, no heartbeat, a self-deadlock, `windows-rules` or `steam-contact`
  (`runq show ID` gives the reason). A canceled job's `cancelled_by` in `runq show ID` names who
  canceled it: owner, pid, working folder, the parent's command line, and `via` when
  `--cancel-on-detach` did it. `runq history` adds "by OWNER pid N in FOLDER" to the line.
- 75: refused at submit (a cap, an unknown level or kind).
- 76: lost to a WSL restart.
- 69: no daemon.

Options:

- `--owner NAME` (default `$RUNQ_OWNER`, else the worktree's folder name)
- `--level`, `--kind`, `--needs R=N,...`
- `--timeout DUR`, `--expect DUR`, `--label TEXT`
- `--after ID` (`--after-ok`)
- `--script FILE` (runs a copy kept in the job folder, so a wiped scratchpad loses nothing)
- `--env NAME`, `--heartbeat DUR`, `--retry-on-lost`, `--keep-home`, `--monitor N`, `--budget-ok WHY`

`RUNQ_LEVEL`, `RUNQ_OWNER`, `RUNQ_TIMEOUT` and `RUNQ_EXPECT` in the environment stand in for the
options (`RUNQ_TIMEOUT` and `RUNQ_EXPECT` win over a script's own estimate).

### Levels

- `issue`: GitHub issue work. Due at once.
- `release`: release QA. Due at once.
- `user`: the user's requests. Due after 30 min.
- `study`: A/B and measurement series. Due after 3 h. The default.
- `burndown`: due after 8 h.

The agent passes its own level; `issue` and `release` are allowed and logged in
`~/.local/state/oni-runq/levels.log`.

How the queue orders jobs:

- A queued job is due after its level's bound.
- Due jobs go ahead of every job not yet due, by level and then by submit time. So a
  higher-level job that becomes due goes ahead of lower-level jobs due earlier.
- Running jobs are never preempted.
- Within a level, the owner with the least service over the last 24 h goes first, so one agent's
  back-to-back runs interleave with another's.

### Kinds and resources

| Kind | Resources | Timeout |
|---|---|---|
| `light` | none (runs beside a perf job) | 30 min |
| `generic` (the default) | cpu=2, mem=2 | 60 min |
| `build` | cpu=6, mem=6 | 30 min |
| `check` | cpu=8, mem=8 (never beside a perf job) | 45 min |
| `linux-player` | a lane, mem=6, cpu=3, a player | 60 min |
| `e2e` | lanes, players, memory and cores as `scripts/e2e.py` computes them | 3 h |
| `windows` | the Windows slot | 60 min |
| `win-perf` | the Windows slot, the perf slot, a quiet machine; High priority for the game | 45 min |
| `linux-perf` | the perf slot, a quiet machine, mem=15, cpu=4, a player | 60 min |
| `perf` | the perf slot, a quiet machine, mem=4, cpu=4, no player (a benchmark or profile that starts none) | 60 min |
| `qa` | `qa.sh`'s stages, one `runq phase --kind qa-STAGE` each | 3 h |

The machine: lanes 1-19 (less reserved and busy ones), 40 GB and 4 players, 14 cores, one
Windows slot, one perf slot.

- **Perf jobs.** While a perf job runs nothing else that loads the machine runs (only `light`
  jobs). A perf job at the head of the queue holds new work back until the running jobs end.
- **All or nothing.** A job starts only when every resource it needs is free; it never holds
  part of them. A later job may start ahead of a waiting one only when it fits beside that one's
  reservation for its whole timeout.
- **Quiet.** `quiet` waits at most 15 minutes for the CPU outside runq to go under 2 cores, then
  starts the job flagged noisy (`RUNQ_NOISY=1`, and `noisy` in its record). The 15 minutes start
  again when something else held the job up in between (the user's game, a hold, a resource).
  The CPU of runq's jobs is not outside runq: their units and the scopes their players run in.
- **The user's game.** While the user is in ONI, no `win-perf` or `quiet` job starts: a
  measurement beside their game is worthless. Functional Windows jobs (QA, repros, checks,
  compares) still run, unfocused on monitor 2. When the user wants the machine to themselves,
  `runq hold windows [--for 3h]` keeps every job that needs the Windows slot from starting until
  `runq release windows` or the hold expires (`runq status` shows the hold). A job held back
  either way waits holding nothing, and others run meanwhile. The user is in ONI when a game of
  theirs runs: one started from a Steam library, Moono's own install (`%LOCALAPPDATA%\oni-moono`)
  or their Downloads folder (a test build), with no test run home. Moono's launcher alone doesn't
  count: a player that hasn't loaded the game's sound or simulation library a minute after its
  start, with no game under it. Steam's RunningAppID counts for nothing, as
  test games set it and it outlives them.
- **Background games.** Games run from the folders in `background_game_paths` (by default
  onimaxxing's copies under `E:\Development\`: TestingNotIncluded, SimNotIncluded,
  DataNotIncluded, u59bake, and OniSnapshot's) are a background load. They hold back only
  `win-perf` and `quiet` jobs, are never the user's game, and runq never kills them.

### Caps

- 2 running jobs per owner (burndown: 1).
- 20 queued.
- 4 h of the Windows or perf slot queued or running per owner (counted by `--expect`, else the
  label's median duration, else the timeout).

More is refused with exit 75 and the forecast; ask the user, then pass `--budget-ok 'REASON'`.

### Leases

- **Timeout.** A job past its timeout is stopped (124).
- **Idle slot.** A job that holds the Windows or perf slot with no game of its run home and its
  cgroup under 2% of a core is flagged after 10 minutes and stopped after 20 (`idle-held`, 137).
  A pause between launches is `runq phase` or a chain of jobs, never a sleep inside a held slot.
- **Self-deadlock.** A wrapped script that takes `perf.lock` or `windows-game.lock` itself,
  which runq already holds for its job, would wait forever. It is stopped at once
  (`self-deadlock`).

## What each job gets

- A folder of its own, `~/oni-runs/ID/`: `out.log`, `result.json`, `job.json`, `cmd` (the
  command, or the `--script` copy), and `out/` (`$RUNQ_OUT`) for the job's artifacts. Folders stay
  14 days (failed jobs 30, `touch ~/oni-runs/ID/keep` pins one), 50 GB in all.
- A transient systemd service, `runq-ID-N.service`, in `oni-tests.slice` (OOM score 1000, the
  slice's memory cap). The daemon starts the command, not the caller's shell. The command runs
  in the caller's working folder with the caller's environment filtered:
  - These stay: `PATH`, `HOME`, `LANG`, `DOTNET_*`, `E2E_*`, `QA_*`, `ONI_*`, `ALLOC_*`,
    `PROBE_*`, `MESA_*`, `GALLIUM_DRIVER`, `WSLENV`, the proxy variables (`http_proxy`, `HTTPS_PROXY`,
    `no_proxy` and the rest) and a few more. `job.json` and `env.json` hold their values, so
    runq writes them readable by the user alone.
  - These go: `DISPLAY`, `WAYLAND_DISPLAY`, `PULSE_SERVER` and SSH agents.
  - `--env NAME` keeps another.
- `RUNQ_JOB`, `RUNQ_DIR`, `RUNQ_OUT`, `RUNQ_OWNER`, `RUNQ_LEVEL`, `RUNQ_KIND`, `RUNQ_LANES` (the
  granted lane numbers, `3,4`), `E2E_MEMORY_GB` and `E2E_MAX_PLAYERS` for jobs with players,
  `ONI_CONTAINED=1`, `ONI_HOST_NO_DIALOG=1` listed in `WSLENV`, and no sound (`PULSE_SERVER` to
  nothing, `SDL_AUDIODRIVER=dummy`).
- Windows processes started the way a terminal starts them: through a WSL session's interop
  socket (`WSL_INTEROP`), one the daemon checks.
  - A systemd unit's default is the socket of WSL's own init. It starts them with Windows'
    PreferSystem32Images mitigation, which their children inherit. A DLL beside an executable
    then loses to System32's of the same name (Unity Doorstop's `winhttp.dll` in the original's
    copy never loaded, so `original-windows.sh` failed its isolation check).
  - Windows-slot jobs wait while no such socket exists (a WSL terminal provides one).
    `runq status` names the one in use.
- With the Windows slot:
  - `%TEMP%\oni-runq\ID\stage` (`ONI_WIN_STAGE`, where `run-windows.sh` stages the host) and
    `%TEMP%\oni-runq\ID\home` (`ONI_RUN_HOME`, unless the caller set its own), the run home's
    volume settings at 0, and `ONI_WIN_MONITOR=2` whatever the caller set. The volumes go in the
    game data folder the run home's launcher records (`AppData\Local\oni-moono\data-folder.json`),
    else Documents'; with a record that can't be read or names a missing folder, nowhere, so
    the default never gets game data a test didn't put there.
  - `--monitor N` puts one job on monitor N in place of 2: its `ONI_WIN_MONITOR`, and the
    monitor its games must be on. Only for runs the user allowed there; `runq show` has it as
    `monitor`.
  - When the job ends, its game is killed by its run home (never by process name) and the
    folder is removed (`--keep-home` keeps it).
  - A job's own games (run from, or naming, its stage or run home) are recorded and killed with
    it by pid and start time. A game that only started while it ran is never its own.
  - While a Windows job runs, the daemon reads its games' command lines every few seconds. A
    game of the job's that lacks `--no-focus` (ours), is not on monitor 2, or was started with
    the flag that pins the pointer over it is killed at once and the job stopped
    (`windows-rules`, 137, the reason naming what it broke).
  - Every Windows job's game gets power throttling (EcoQoS) off, as a throttled test game runs
    many times slower. A `win-perf` job's also gets the High priority class, the others Normal.
  - runq never focuses a window or moves the pointer.
- No contact with the user's Steam: a Windows job whose own game Steam tracks as ONI running (Steam's
  `logs\gameprocess_log.txt`) is stopped (`steam-contact`), and test games outside runq that Steam
  tracks are named under OUTSIDE RUNQ.
- A heartbeat lease with `--heartbeat DUR`: `runq beat` from inside the job.

## The migrated scripts

`scripts/check.sh`, `scripts/e2e.py`, `scripts/qa.sh`, `scripts/alloc-compare.py run`,
`scripts/run-windows.sh`, `scripts/original-windows.sh` and `scripts/run.sh` queue themselves
through runq: run them as before and they re-run as a job of their kind.

| Script | Kind |
|---|---|
| `check.sh` | `check` |
| `e2e.py` | `e2e`: a lane, a player and 3 cores per `--lanes`, the specs' largest memory; the timeout from the number of runs |
| `qa.sh` | `qa`, then `qa-unit`, `qa-dogfood`, `qa-verify`, `qa-perf` (the perf slot, quiet) and `qa-memory` per stage |
| `alloc-compare.py run` | `linux-perf` (memory `ALLOC_GB`) |
| `run-windows.sh`, `original-windows.sh` | `windows`, or `RUNQ_KIND=win-perf` for frame-rate runs |
| `run.sh` | `linux-player` |

Inside a job (`RUNQ_JOB` set) they run directly, so a script the daemon runs never queues itself
again:

- `e2e.py` uses the granted lanes, and neither waits for perf jobs nor counts its players in the
  budget (runq's grant stands in for both).
- `qa.sh`'s perf stage takes no lock and waits for no quiet machine.
- `alloc-compare.py` skips its perf queue.

Other scripts that take `perf.lock`, `perf.wanted` or `windows-game.lock` themselves (the local
sweep and queue scripts) must drop those claims before they run as runq jobs: runq takes the
locks for its jobs.

### The kill switch

Three things send the migrated scripts back to their old direct path, with the old locks:

- `RUNQ=off` in the environment, or `enabled = false` in `~/.config/oni-runq/config.toml`.
- A daemon that does not answer (with one line on stderr).
- A GitHub Actions runner (`GITHUB_ACTIONS=true`). runq would start a daemon there, and a script
  queued through it would lose the caller's X display, as every job does.

## Living beside the old locks

Until no script takes them directly, runq and the old locks see each other:

- A runq job's shim takes the old locks of its grant without blocking, perf first, then
  windows: `perf.lock` exclusively and `perf.wanted` for a perf job, `windows-game.lock` for the
  Windows slot, `lane-L.lock` for its lanes (`e2e.py` takes its own), and `players.json` entries
  for its players. If an old script took one in between, the job is requeued ahead of its level.
- Holders of the old locks outside runq count as occupants: a shared `perf.lock` holder or a
  `players.json` entry as a player, an exclusive holder or a live `perf.wanted` as a perf job,
  `windows-game.lock` or a test game started outside runq as the Windows slot taken. So do a
  running `qa.sh` (15 GB) and the sweep and measurement scripts `e2e.py` calls perf jobs.
  `runq status` lists them under OUTSIDE RUNQ, with their pids and command lines.
- A process counts as `qa.sh` or a perf job by the program it runs, past `bash`, `sh`, `python3`
  and `env` and their options: `bash scripts/qa.sh verify` is a `qa.sh`. A string elsewhere in
  the arguments does not count. So these are not occupants: runq's own processes (`runq run`,
  `submit` or `wait`, from the worktree or the installed copy, and the daemon), a shell given a
  command string (`bash -c "... scripts/runq run -- scripts/qa.sh"`, an agent's shell waiting on
  runq), and wrappers such as `flock`, `timeout` and `grep` (their child is the real process,
  and counts). Processes in a runq job's unit or scope never count. `e2e.py` uses the same rule
  for its own budget.
- When nothing runs and a due job waits only on processes outside runq for 10 minutes
  (`outside_stall_minutes`), `runq status` starts with a WARNING that names the due jobs and
  each such process's pid and command line. If one of them waits on the queue itself, that is a
  deadlock: end that process, or ask its owner to.
- While a perf job waits for load to end, the daemon writes its own pid to `perf.wanted`, so old
  spec runners start no new spec. It does the same once a job is due and only a perf job outside
  runq holds it up, so the old perf claimers start no new run and the wait ends with theirs.
- A migrated script whose caller already holds `perf.lock`, `windows-game.lock` or `perf.wanted`
  (an old-style wrapper, `flock -x perf.lock scripts/qa.sh`) runs directly, as before.

## The daemon

`oni-runqd.service`, a systemd user unit, runs `~/.local/share/oni-runq/VERSION/runq _daemon`.
`runq install` copies the scripts there, so a removed worktree takes nothing with it.

- **Start.** The CLI installs and starts it when it does not answer. There is no linger, so it
  runs while a session of the user's does.
- **State.** `~/.local/state/oni-runq/` (`runq.db`, SQLite; `runq.sock`, mode 0600).
- **Restarts.** Jobs do not depend on it. A daemon restart finds them again by unit name. A WSL
  restart marks the jobs that ran lost (76) and requeues those with `--retry-on-lost`.
- **Log.** `journalctl --user -u oni-runqd`.

Settings are in `~/.config/oni-runq/config.toml`; every default is in `scripts/runqlib/config.py`
(levels, wait bounds, caps, capacity, kinds, idle and quiet limits). For example:

```toml
default_level = "study"
[due_minutes]
study = 120
[caps]
slot_hours_per_owner = 6.0
```

`runq install` again after a change to `scripts/runq` or `scripts/runqlib` (on master) installs
the new version and restarts the daemon; running jobs go on. Until then the daemon runs the old
code, and `runq status` and `runq doctor` say so in a WARNING line.

## For agent briefs

> Run every player, build, check.sh, e2e, perf or Windows run through runq: `scripts/check.sh`,
> `e2e.py`, `qa.sh`, `alloc-compare.py run`, `run-windows.sh`, `original-windows.sh` and `run.sh`
> queue themselves; anything else goes through `scripts/runq run --kind KIND -- CMD`. Never take
> perf.lock, perf.wanted or windows-game.lock yourself, and drop them from scripts you wrap.
> - Set `RUNQ_OWNER=NAME` (your task's short name) and `RUNQ_LEVEL=LEVEL`: `issue` for GitHub issue
>   work, `release` for release QA, `user` for the user's requests, `study` for A/B or
>   measurement series (the default), `burndown` for burndowns.
> - KIND: `check`, `e2e`, `linux-player`, `windows`, `win-perf` (frame rates; also
>   `RUNQ_KIND=win-perf scripts/run-windows.sh`), `linux-perf`, `perf` (a measurement without
>   a player), `build`, `light`, `generic`.
>   More than 4 h of the Windows or perf slot needs the user's OK (`--budget-ok`).
> - Long runs: start them with the Bash tool's run_in_background and do other work or end your
>   turn; you are woken when they exit. `runq run` prints the job id and `~/oni-runs/ID/out`
>   (`$RUNQ_OUT`) first; `runq wait ID` picks a job up again. Do not poll `runq status` in a loop,
>   and do not hand back while a run of yours is queued or running.
> - `scripts/check.sh` runs only the steps the changed files need (docs/DEVELOPMENT.md,
>   "Testing"); release QA runs `scripts/check.sh --full`.
> - Stop a run with `runq cancel ID`. Never `pkill -f`, `killall` or kill by name; never touch a
>   Windows process except through runq.
> - Windows runs: runq gives each its own stage folder and run home, ONI_HOST_NO_DIALOG in
>   WSLENV, volume 0 and monitor 2; keep `--no-focus`, never pass the background flag, never move
>   the pointer or take the focus.
> - `runq status` says what runs and why a job waits. `RUNQ=off` runs a script the old way.
