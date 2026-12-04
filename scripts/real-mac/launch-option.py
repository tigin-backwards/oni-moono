#!/usr/bin/env python3
"""Reads or sets Oxygen Not Included's Steam launch option in an account's localconfig.vdf
(UserLocalConfigStore/Software/Valve/Steam/apps/457140/LaunchOptions), for the macOS sandbox's
Steam checks (scripts/real-mac/steam-sandbox.sh). Steam must be closed: it writes its own copy
back when it quits.

  launch-option.py get LOCALCONFIG
  launch-option.py set LOCALCONFIG VALUE      (an empty VALUE removes the option)
"""

import re
import sys

APP = '457140'
PATH = ['UserLocalConfigStore', 'Software', 'Valve', 'Steam', 'apps', APP]


def tokens(text):
    for m in re.finditer(r'"((?:[^"\\]|\\.)*)"|([{}])|//[^\n]*', text):
        if m.group(1) is not None:
            yield ('s', m.group(1))
        elif m.group(2):
            yield (m.group(2), None)


def parse(text):
    """KeyValues text as nested lists of [key, value-or-list], keys case-insensitive in lookup."""
    stack = [[]]
    key = None
    for kind, value in tokens(text):
        if kind == 's':
            if key is None:
                key = value
            else:
                stack[-1].append([key, value])
                key = None
        elif kind == '{':
            child = []
            stack[-1].append([key, child])
            stack.append(child)
            key = None
        elif kind == '}':
            stack.pop()
    return stack[0]


def write(node, depth=0):
    out = []
    for key, value in node:
        tabs = '\t' * depth
        if isinstance(value, list):
            out.append(f'{tabs}"{key}"\n{tabs}{{\n{write(value, depth + 1)}{tabs}}}\n')
        else:
            out.append(f'{tabs}"{key}"\t\t"{value}"\n')
    return ''.join(out)


def find(node, key, make):
    for entry in node:
        if entry[0].lower() == key.lower() and isinstance(entry[1], list):
            return entry[1]
    if not make:
        return None
    child = []
    node.append([key, child])
    return child


def main():
    if len(sys.argv) < 3 or sys.argv[1] not in ('get', 'set') or (sys.argv[1] == 'set' and len(sys.argv) != 4):
        sys.exit(__doc__)
    path = sys.argv[2]
    with open(path, encoding='utf-8') as f:
        root = parse(f.read())
    node = root
    for key in PATH:
        node = find(node, key, sys.argv[1] == 'set')
        if node is None:
            print('')
            return
    current = next((e[1] for e in node if e[0].lower() == 'launchoptions'), '')
    if sys.argv[1] == 'get':
        print(current.replace('\\"', '"'))
        return
    value = sys.argv[3].replace('\\', '\\\\').replace('"', '\\"')
    node[:] = [e for e in node if e[0].lower() != 'launchoptions']
    if value:
        node.append(['LaunchOptions', value])
    with open(path, 'w', encoding='utf-8') as f:
        f.write(write(root))


main()
