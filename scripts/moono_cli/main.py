"""moono SUBCOMMAND ...: the entry point; each subcommand is a module with main(argv)."""

import sys

from .common import Failure

COMMANDS = {
    'crash': ('crash', 'sum up a crash report: its zip, log, dumps and likely duplicates'),
    'compare': ('compare', 'play a save in the original and in ours, side by side'),
}

USAGE = 'usage: moono SUBCOMMAND [ARGS] (moono SUBCOMMAND --help for its options)\n\nsubcommands:\n' + ''.join(
    f'  {name:9} {what}\n' for name, (_, what) in COMMANDS.items()
)


def main(argv):
    if not argv or argv[0] in ('-h', '--help', 'help'):
        print(USAGE, end='')
        return 0 if argv else 2
    name, rest = argv[0], argv[1:]
    if name not in COMMANDS:
        print(f'moono: no subcommand {name!r}\n\n{USAGE}', end='', file=sys.stderr)
        return 2
    module = __import__(f'moono_cli.{COMMANDS[name][0]}', fromlist=['main'])
    try:
        return module.main(rest)
    except Failure as e:
        print(f'moono {name}: {e}', file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130
