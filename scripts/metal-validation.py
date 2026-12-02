#!/usr/bin/env python3
"""Metal API validation's verdict over a player's output (.github/workflows/macos.yml): with
MTL_DEBUG_LAYER=1 and MTL_DEBUG_LAYER_ERROR_MODE=nslog, Metal's debug layer prints "Metal API
Validation Enabled" at start-up and each invalid use as "-[MTLDebug... failed assertion `...'"
to stderr ("Validating your app's Metal API usage", Apple's Xcode documentation). Fails when a
file has a validation error, or when no file says validation was on.

  metal-validation.py FILE...

Errors are printed once each (their text cut at 400 characters), with how often they came. Not
part of the product."""

import collections
import re
import sys

ENABLED = 'Metal API Validation Enabled'
# The debug layer's errors: an NSLog line holding a -[MTLDebug...] method and its failed assertion.
ERROR = re.compile(r'(-\[MTL(?:Debug|ToolsLayer|GPUDebug)\w*\s[^\]]*\].*?failed assertion.*|failed assertion `.*)')
WARNING = re.compile(r'-\[MTL(?:Debug|ToolsLayer)\w*\s[^\]]*\].*[Ww]arning.*')
# What a line's NSLog prefix adds (time, process, pid): left out of the counts.
PREFIX = re.compile(r'^\S+ \S+ \S+\[\d+:\w+\] ')


def scan(paths):
    enabled = 0
    errors, warnings = collections.Counter(), collections.Counter()
    for path in paths:
        try:
            text = open(path, errors='replace').read()
        except OSError as e:
            print(f'metal-validation: {path}: {e}')
            continue
        enabled += text.count(ENABLED)
        for line in text.splitlines():
            line = PREFIX.sub('', line.strip())
            m = ERROR.search(line)
            if m:
                errors[m.group(1)[:400]] += 1
            elif WARNING.search(line):
                warnings[line[:400]] += 1
    return enabled, errors, warnings


def main():
    paths = sys.argv[1:]
    if not paths:
        sys.exit(__doc__.split('\n\n')[2].strip())
    enabled, errors, warnings = scan(paths)
    for text, n in errors.most_common():
        print(f'  ERROR x{n}: {text}')
    for text, n in warnings.most_common(20):
        print(f'  warning x{n}: {text}')
    print(f'metal validation: on in {enabled} launch(es), {sum(errors.values())} error(s) ({len(errors)} kinds), {sum(warnings.values())} warning(s)')
    if not enabled:
        print('metal validation: FAIL: no output says validation was on')
        sys.exit(1)
    sys.exit(1 if errors else 0)


if __name__ == '__main__':
    main()
