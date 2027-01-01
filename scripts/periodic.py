#!/usr/bin/env python3
"""The periodic e2e tests (tests/e2e/periodic.txt) kept fresh: each one's last result in our
player, and a run of those whose result is oldest.

    scripts/periodic.py                   every test's last result, the oldest first
    scripts/periodic.py --days 14         only those with none in the last 14 days (exit 1: some)
    scripts/periodic.py --record RUN.json [NAME...]   takes results from e2e.py's out/e2e/runs/*.json
    scripts/periodic.py --run N           runs the N oldest and records them (queues through runq)

Results are in tests/e2e/periodic-results.tsv: name, date, verdict, and a note, kept by hand,
that says why a test fails or is skipped. A note stays until the test passes."""

import argparse
import datetime
import json
import os
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LIST = os.path.join(ROOT, 'tests/e2e/periodic.txt')
RESULTS = os.path.join(ROOT, 'tests/e2e/periodic-results.tsv')


def tests(path=LIST):
    """Each test's name and its line of the list (its settings with it)."""
    with open(path) as f:
        lines = [line.split('#')[0].strip() for line in f]
    return {line.split()[0]: line for line in lines if line}


def read(path=RESULTS):
    if not os.path.exists(path):
        return {}
    with open(path) as f:
        rows = [line.rstrip('\n').split('\t') for line in f if line.strip() and not line.startswith('#')]
    return {r[0]: (r[1], r[2], r[3] if len(r) > 3 else '') for r in rows}


def write(results, path=RESULTS):
    with open(path, 'w') as f:
        f.write('# name\tdate\tverdict\tnote (scripts/periodic.py)\n')
        f.writelines('\t'.join((name, *results[name])).rstrip('\t') + '\n' for name in sorted(results))


def record(results, names, runs):
    """`results` with the newest run of each test in our player. e2e.py's runs name a spec
    without its folder."""
    by_spec = {name.rsplit('/', 1)[-1]: name for name in names}
    for run in sorted(runs, key=lambda r: r.get('started') or ''):
        name = by_spec.get(run.get('spec'))
        if not name or run.get('player') != 'ours' or not run.get('started'):
            continue
        date, verdict, note = run['started'][:10], run.get('verdict') or 'none', results.get(name, ('', '', ''))[2]
        if date >= results.get(name, ('',))[0]:
            results[name] = (date, verdict, '' if verdict == 'pass' else note)
    return results


def oldest(results, names):
    return sorted(names, key=lambda n: (results.get(n, ('',))[0], n))


def load(path):
    with open(path) as f:
        return json.load(f)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--days', type=int)
    parser.add_argument('--record', metavar='RUN.json', nargs='+')
    parser.add_argument('--run', type=int, metavar='N')
    args = parser.parse_args()
    names, results = tests(), read()
    if args.record:
        runs = [r for path in args.record for r in load(path)]
        write({n: v for n, v in record(results, names, runs).items() if n in names})
        return 0
    if args.run:
        with tempfile.NamedTemporaryFile('w', suffix='.txt') as chosen, tempfile.NamedTemporaryFile(suffix='.json') as out:
            chosen.writelines(names[n] + '\n' for n in oldest(results, names)[: args.run])
            chosen.flush()
            status = subprocess.run(
                [os.path.join(ROOT, 'scripts/e2e.py'), '--player', 'ours', '--results', out.name, '--list', chosen.name], cwd=ROOT
            ).returncode
            write(record(results, names, load(out.name)))
        return status
    since = (datetime.date.today() - datetime.timedelta(days=args.days)).isoformat() if args.days is not None else '9999'
    due = [n for n in oldest(results, names) if results.get(n, ('',))[0] < since]
    for name in due:
        print('\t'.join((name, *results.get(name, ('never', '', '')))).rstrip('\t'))
    return 1 if args.days is not None and due else 0


if __name__ == '__main__':
    sys.exit(main())
