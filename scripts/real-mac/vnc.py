#!/usr/bin/env python3
"""The rented Mac's screen over VNC (scripts/real-mac/real-mac.sh, docs/research/macos-metal.md §19.6):
read-only captures while parts run, and the privacy grants macOS asks a person for.

    vnc.py capture OUT.png              one framebuffer read (no input is sent)
    vnc.py watch DIR [--every 600] [--hours 5]
                                        a capture every --every seconds into DIR, each labeled in
                                        DIR/index.tsv with the running part's last `==` line
    vnc.py ocr IMAGE                    the text OCR finds in a capture, with its centers
    vnc.py grant [--dry-run] [--service accessibility,input,screen] [--program PATH ...]
                 [--plus X,Y] [--out DIR]
                                        System Settings opened at each pane (over SSH, in the GUI
                                        session), each program added with + (which also turns an
                                        existing entry on), the password typed when macOS asks,
                                        System Settings closed, then the access checked over SSH.
                                        A capture after every step goes to --out. --dry-run sends
                                        no input and opens nothing: it reads the screen and
                                        prints the plan.

The connection: an SSH tunnel to the Mac's port 5900 (the host, user and key from
out/real-mac.env, as real-mac.sh reads them), and Apple's authentication (RFB security type 30,
Diffie-Hellman) with the Mac user's name and password. The password is the first line of
standard input; it is kept in memory and never printed or written:

    scw apple-silicon server get ID zone=fr-par-1 -o json \\
        | python3 -I -c 'import json, sys; print(json.load(sys.stdin)["sudo_password"])' \\
        | out/vnc-venv/bin/python -I scripts/real-mac/vnc.py capture out/screen.png

The Python: a venv with vncdotool (its ARD authentication) and rapidocr_onnxruntime (the OCR):
    python3 -m venv --without-pip out/vnc-venv
    python3 -m pip --python out/vnc-venv/bin/python install vncdotool rapidocr_onnxruntime

Captures whose text names a credential page (Scaleway's console, API keys) are dropped. Captures
stay under out/. Not part of the product."""

import argparse
import os
import shlex
import socket
import subprocess
import sys
import time
import warnings

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

# Privacy & Security panes: the URL anchor, and the pane's title as OCR reads it.
SERVICES = {
    'accessibility': ('Privacy_Accessibility', 'Accessibility'),
    'input': ('Privacy_ListenEvent', 'Input Monitoring'),
    'screen': ('Privacy_ScreenCapture', 'Screen'),
}
# What runs our tools: SSH sessions' responsible process (TCC's attribution for commands started
# over SSH, also for jobs started with launchctl asuser from one), and the input helper.
DEFAULT_PROGRAMS = ['/usr/libexec/sshd-keygen-wrapper', '~/oni-real-mac/tools/macinput']
# vncdotool's ARD authentication is finite-field Diffie-Hellman, as Apple's type 30 is.
warnings.filterwarnings('ignore', message='Diffie-Hellman over finite fields')
CREDENTIAL_WORDS = ('scaleway', 'api key', 'secret key', 'access key', 'console.')


def die(msg):
    print(f'vnc: {msg}', file=sys.stderr)
    sys.exit(1)


def config():
    conf = {}
    path = os.environ.get('REAL_MAC_CONFIG', os.path.join(ROOT, 'out', 'real-mac.env'))
    if os.path.isfile(path):
        for line in open(path):
            key, _, value = line.strip().partition('=')
            if key in ('REAL_MAC_HOST', 'REAL_MAC_USER', 'REAL_MAC_PORT', 'REAL_MAC_KEY'):
                conf[key] = value
    for key in ('REAL_MAC_HOST', 'REAL_MAC_USER', 'REAL_MAC_PORT', 'REAL_MAC_KEY'):
        if os.environ.get(key):
            conf[key] = os.environ[key]
    if not conf.get('REAL_MAC_HOST') or not conf.get('REAL_MAC_USER'):
        die(f'set REAL_MAC_HOST and REAL_MAC_USER (environment or {path})')
    return conf


class Mac:
    """SSH to the Mac and a tunnel to its VNC port."""

    def __init__(self, conf):
        self.conf = conf
        self.ssh = ['ssh', '-p', conf.get('REAL_MAC_PORT', '22'), '-o', 'BatchMode=yes', '-o', 'ControlPath=none', '-o', 'ServerAliveInterval=30']
        if conf.get('REAL_MAC_KEY'):
            self.ssh += ['-i', os.path.expanduser(conf['REAL_MAC_KEY'])]
        self.target = f"{conf['REAL_MAC_USER']}@{conf['REAL_MAC_HOST']}"
        self.user = conf['REAL_MAC_USER']
        self.tunnel = None
        self.port = None

    def run(self, command, check=False):
        out = subprocess.run(self.ssh + [self.target, command], capture_output=True, text=True, timeout=120)
        if check and out.returncode != 0:
            die(f'on the Mac: {command}: {out.stderr.strip()}')
        return out.stdout

    def gui(self, command):
        """COMMAND in the logged-in user's GUI session, as on-mac.sh's jobs run."""
        return self.run(f'sudo -n launchctl asuser "$(id -u)" sudo -n -u "$USER" {command}')

    def open_tunnel(self):
        with socket.socket() as s:
            s.bind(('127.0.0.1', 0))
            self.port = s.getsockname()[1]
        self.tunnel = subprocess.Popen(
            self.ssh + ['-N', '-o', 'ExitOnForwardFailure=yes', '-L', f'127.0.0.1:{self.port}:localhost:5900', self.target],
            stdin=subprocess.DEVNULL,
        )
        for _ in range(100):
            if self.tunnel.poll() is not None:
                die('the SSH tunnel did not start')
            try:
                socket.create_connection(('127.0.0.1', self.port), timeout=1).close()
                return
            except OSError:
                time.sleep(0.2)
        die('the SSH tunnel did not open')

    def close(self):
        if self.tunnel:
            self.tunnel.terminate()
            self.tunnel.wait()


class Screen:
    """One VNC connection (Apple's authentication); input only through the methods that say so."""

    def __init__(self, mac, password):
        from vncdotool import api

        self.api = api
        self.client = api.connect(f'127.0.0.1::{mac.port}', password=password, username=mac.user, timeout=30)
        self.client.factory.force_caps = True

    def capture(self, path):
        self.client.captureScreen(path)

    def click(self, x, y):
        self.client.mouseMove(int(x), int(y))
        time.sleep(0.2)
        self.client.mousePress(1)

    def type(self, text, delay=0.05):
        for ch in text:
            self.client.keyPress(ch)
            time.sleep(delay)

    def key(self, name):
        self.client.keyPress(name)

    def close(self):
        self.client.disconnect()


_ocr = None


def ocr(path):
    """[(text, (cx, cy), score)] for the text in PATH."""
    global _ocr
    if _ocr is None:
        from rapidocr_onnxruntime import RapidOCR

        _ocr = RapidOCR()
    result, _ = _ocr(path)
    found = []
    for box, text, score in result or []:
        xs = [p[0] for p in box]
        ys = [p[1] for p in box]
        found.append((text, ((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2), float(score)))
    return found


def find(found, needle, exact=False):
    needle = needle.lower()
    hits = [f for f in found if (f[0].strip().lower() == needle if exact else needle in f[0].lower())]
    return hits


def credential_page(found):
    text = ' '.join(f[0].lower() for f in found)
    return any(w in text for w in CREDENTIAL_WORDS)


def read_password():
    if sys.stdin.isatty():
        die("the Mac user's password goes on standard input (piped; see the header)")
    password = sys.stdin.readline().rstrip('\n')
    if not password:
        die('no password on standard input')
    return password


def connect(args):
    mac = Mac(config())
    password = read_password()
    mac.open_tunnel()
    return mac, password


def cmd_capture(args):
    mac, password = connect(args)
    try:
        screen = Screen(mac, password)
        screen.capture(args.out)
        screen.close()
    finally:
        mac.close()
    if credential_page(ocr(args.out)):
        os.remove(args.out)
        die('the capture showed a credential page; dropped')
    print(args.out)


def running_part(mac):
    """The last `== ...` line of the most recent part's log on the Mac."""
    out = mac.run('f=$(ls -t oni-real-mac/results/*/*/*.log 2> /dev/null | head -1); [ -n "$f" ] && echo "$f" && grep "^==" "$f" | tail -1')
    lines = out.strip().splitlines()
    part = lines[0].split('/')[-2] if lines else ''
    return part, (lines[1] if len(lines) > 1 else '')


def cmd_watch(args):
    mac, password = connect(args)
    os.makedirs(args.dir, exist_ok=True)
    index = os.path.join(args.dir, 'index.tsv')
    end = time.time() + args.hours * 3600
    try:
        while time.time() < end:
            stamp = time.strftime('%H%M%S')
            path = os.path.join(args.dir, f'{stamp}.png')
            try:
                part, line = running_part(mac)
                screen = Screen(mac, password)
                screen.capture(path)
                screen.close()
                note = 'ok'
                if credential_page(ocr(path)):
                    os.remove(path)
                    note = 'dropped: credential page'
                with open(index, 'a') as f:
                    f.write(f'{stamp}\t{part}\t{line}\t{note}\n')
                print(f'vnc: {stamp} {part} {line} {note}', flush=True)
            except Exception as e:  # a dropped connection loses one capture, not the watch
                print(f'vnc: {stamp} capture failed: {e}', flush=True)
                if mac.tunnel.poll() is not None:
                    mac.open_tunnel()
            time.sleep(args.every)
    finally:
        mac.close()


def cmd_ocr(args):
    for text, (x, y), score in ocr(args.image):
        print(f'{x:6.0f} {y:6.0f} {score:.2f} {text}')


class Grant:
    def __init__(self, args):
        self.args = args
        self.mac, self.password = connect(args)
        self.out = args.out
        os.makedirs(self.out, exist_ok=True)
        self.step = 0
        self.screen = Screen(self.mac, self.password)
        home = self.mac.run('echo $HOME').strip() or f'/Users/{self.mac.user}'
        self.programs = [p.replace('~', home, 1) if p.startswith('~') else p for p in (args.program or DEFAULT_PROGRAMS)]
        self.plus = tuple(int(v) for v in args.plus.split(',')) if args.plus else None

    def snap(self, label):
        self.step += 1
        path = os.path.join(self.out, f'{self.step:02d}-{label}.png')
        time.sleep(1.5)
        self.screen.capture(path)
        found = ocr(path)
        print(f'vnc: capture {path}', flush=True)
        return found

    def stop(self, why):
        print(f'vnc: stopped: {why} (the captures are in {self.out})', file=sys.stderr)
        if not self.args.dry_run:
            self.mac.gui('/usr/bin/killall "System Settings"')
        sys.exit(1)

    def wait_for(self, label, *needles, tries=6):
        for _ in range(tries):
            found = self.snap(label)
            for n in needles:
                if find(found, n):
                    return found, n
            time.sleep(1)
        return found, None

    def authenticate(self, found):
        """macOS's password sheet, when one shows: the password typed, then Return."""
        if find(found, 'password') or find(found, 'modify settings') or find(found, 'unlock'):
            self.screen.type(self.password)
            self.screen.key('enter')
            time.sleep(2)
            return True
        return False

    def plus_button(self, found):
        if self.plus:
            return self.plus
        hits = [f for f in found if f[0].strip() in ('+', '十', '+-', '+ -', '+−')]
        return hits[0][1] if hits else None

    def add(self, service, program):
        found = self.snap(f'{service}-before-{os.path.basename(program)}')
        plus = self.plus_button(found)
        if not plus:
            self.stop(f'no + button found in the {service} pane: pass --plus X,Y from the capture')
        print(f'vnc: {service}: + at {plus[0]:.0f},{plus[1]:.0f} for {program}')
        if self.args.dry_run:
            return
        self.screen.click(*plus)
        found, hit = self.wait_for(f'{service}-after-plus', 'password', 'modify settings', 'cancel', 'open')
        if hit in ('password', 'modify settings'):
            self.authenticate(found)
            found, hit = self.wait_for(f'{service}-after-password', 'cancel', 'open')
        if hit not in ('cancel', 'open'):
            self.stop(f'no file panel after + in the {service} pane')
        # In an open panel, "/" opens Go to Folder with the slash typed; the sheet takes a moment
        # to open, and keys typed before it has focus are lost (macOS 27 dropped "Us" of /Users).
        self.screen.type(program[0])
        time.sleep(1.5)
        self.screen.type(program[1:])
        time.sleep(1)
        self.snap(f'{service}-path')
        self.screen.key('enter')
        time.sleep(1.5)
        self.screen.key('enter')
        found = self.snap(f'{service}-added-{os.path.basename(program)}')
        # Screen Recording asks whether to quit the program now; the tools are not running.
        later = find(found, 'later', exact=True)
        if later:
            self.screen.click(*later[0][1])
            found = self.snap(f'{service}-later')
        if self.authenticate(found):
            found = self.snap(f'{service}-after-password-2')
        if not find(found, os.path.basename(program)):
            self.stop(f'{os.path.basename(program)} is not listed in the {service} pane after adding it')

    def run(self):
        services = self.args.service.split(',')
        for s in services:
            if s not in SERVICES:
                die(f'unknown service {s} ({", ".join(SERVICES)})')
        found = self.snap('start')
        if find(found, 'system settings', exact=True) and not self.args.dry_run:
            self.stop('System Settings is already open')
        try:
            for s in services:
                anchor, title = SERVICES[s]
                url = f'x-apple.systempreferences:com.apple.preference.security?{anchor}'
                print(f'vnc: {s}: open {url}')
                if self.args.dry_run:
                    for p in self.programs:
                        print(f'vnc:   + then {p}, the password if asked, Return, Return')
                    continue
                self.mac.gui(f'/usr/bin/open {shlex.quote(url)}')
                found, hit = self.wait_for(f'{s}-pane', title)
                if not hit:
                    self.stop(f'the {title} pane did not show')
                for p in self.programs:
                    self.add(s, p)
        finally:
            if not self.args.dry_run:
                self.mac.gui('/usr/bin/killall "System Settings"')
                self.snap('closed')
            self.screen.close()
            self.mac.close()
        if self.args.dry_run:
            return
        # Run only after the grant: while Accessibility is not granted, the check starts
        # universalAccessAuthWarn on the Mac.
        print('vnc: access over SSH:')
        print(self.mac.run('bash oni-real-mac/src/scripts/real-mac/on-mac.sh access'))


def cmd_grant(args):
    Grant(args).run()


def main():
    p = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    sub = p.add_subparsers(dest='cmd', required=True)
    c = sub.add_parser('capture')
    c.add_argument('out')
    w = sub.add_parser('watch')
    w.add_argument('dir')
    w.add_argument('--every', type=int, default=600)
    w.add_argument('--hours', type=float, default=5)
    o = sub.add_parser('ocr')
    o.add_argument('image')
    g = sub.add_parser('grant')
    g.add_argument('--dry-run', action='store_true')
    g.add_argument('--service', default='accessibility,input,screen')
    g.add_argument('--program', action='append')
    g.add_argument('--plus', help='X,Y of the + button when OCR does not find it')
    g.add_argument('--out', default=os.path.join(ROOT, 'out', 'real-mac-grant', time.strftime('%Y%m%d-%H%M%S')))
    args = p.parse_args()
    {'capture': cmd_capture, 'watch': cmd_watch, 'ocr': cmd_ocr, 'grant': cmd_grant}[args.cmd](args)
    if args.cmd != 'ocr':
        from vncdotool import api

        api.shutdown()


if __name__ == '__main__':
    main()
