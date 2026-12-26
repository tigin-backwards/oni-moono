#!/usr/bin/env python3
"""What the player gives the driver and the window system, recorded, and two recordings compared:
the gates of docs/research/own-bindings.md (today's build against itself gives the noise). Linux,
software renderers, on an Xvfb of its own.

    scripts/bindings-baseline.py fetch
        The call recorders, pinned, into out/local-tools/call-recorders (nothing is installed):
        apitrace for OpenGL; for Vulkan LunarG's api_dump layer, out of the SDK archive
        scripts/get-vulkan-validation.sh keeps.
    scripts/bindings-baseline.py run OUT [--renderer opengl|vulkan] [--only scenes|game|modes] [--player EXE] [--env NAME=VALUE]... [--game DIR] [--steam LIB]
        One recording of the release build (E2E's game and Steam double from out/local-tools/qa.env):
        - scenes: the host's --device-scenes (src/OniMoono.Host/DeviceScenes.cs) with every call
          recorded: OUT/scenes/*.png and OUT/calls/THREAD.txt, addresses and handles numbered
          in the order each thread first names them; and every call of stb, shaderc, VMA and GLFW
          (tools/LibraryCallTrace), OUT/library-calls/LIBRARY-THREAD.txt;
        - game: the main menu at a fixed frame (OUT/menu.png; the game's clocks advance 1/60 s a
          frame), then keys, text, buttons, wheel and pointer from XTEST and the window moved and
          resized by the X server: OUT/input.txt and OUT/window.txt, what the window's handlers got,
          and OUT/glfw-calls/game-THREAD.txt, the calls of GLFW but for those of every frame;
        - modes: the main menu under a window manager (scripts/e2e-wm.py), its window taken through
          each full-screen mode and size by the game's own way of asking, then quit:
          OUT/window-modes.txt and OUT/glfw-calls/modes-THREAD.txt.
        --env sets a variable of the player's for the scenes (ONI_VULKAN_ROUTE=glcore: every
        program compiled by shaderc).
    scripts/bindings-baseline.py perf OUT [--label A] [--renderer opengl|vulkan] [--save SAVE] [--game DIR] [--steam LIB]
        One launch of scripts/perf-spread.py on a small save: 3 windows of 300 frames paused, 3
        running (OUT/run; `perf-spread.py summary OUT A/run B/run` compares two).
    scripts/bindings-baseline.py compare A B [--expect NAME]
        The builds recorded, and every part of two recordings; exit 1 when any differs by more than
        EXPECTED[NAME] lists, or a recording is not whole. The menu's pictures are for looking
        at: its animations start after a load that takes another number of frames each time.

`run` and `perf` queue themselves through runq (docs/RUNQ.md)."""

import argparse
import ctypes
import difflib
import fnmatch
import glob
import hashlib
import io
import json
import os
import random
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import time
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TOOLS = os.path.join(ROOT, 'out', 'local-tools', 'call-recorders')
APITRACE = (
    'https://github.com/apitrace/apitrace/releases/download/14.0/apitrace-14.0-Linux.tar.bz2',
    '3d32d9a493c9fece4b09efc9d4b987512d8716a8a5210e294ac58cc9343f8ec7',
)
MENU_FRAME = 600


def main_checkout():
    common = subprocess.run(['git', '-C', ROOT, 'rev-parse', '--path-format=absolute', '--git-common-dir'], capture_output=True, text=True, check=True)
    return os.path.dirname(common.stdout.strip())


# ---- fetch ----


def sha256(path):
    digest = hashlib.sha256()
    with open(path, 'rb') as f:
        while block := f.read(1 << 20):
            digest.update(block)
    return digest.hexdigest()


def fetch():
    os.makedirs(TOOLS, exist_ok=True)
    url, wanted = APITRACE
    archive = os.path.join(TOOLS, os.path.basename(url))
    if not os.path.exists(archive) or sha256(archive) != wanted:
        with urllib.request.urlopen(url) as response, open(archive, 'wb') as f:
            shutil.copyfileobj(response, f)
        if sha256(archive) != wanted:
            os.remove(archive)
            sys.exit(f"bindings-baseline: {url}: SHA-256 differs from the pinned one")
    folder = os.path.join(TOOLS, 'apitrace')
    shutil.rmtree(folder, ignore_errors=True)
    with tarfile.open(archive, 'r:bz2') as tar:
        members = [m for m in tar if m.isfile() and m.name.split('/', 1)[1] in ('bin/apitrace', 'lib/apitrace/wrappers/glxtrace.so')]
        for m in members:
            m.name = m.name.split('/', 1)[1]
        tar.extractall(folder, members, filter='data')
    # The version and checksum of the SDK are get-vulkan-validation.sh's.
    with open(os.path.join(ROOT, 'scripts', 'get-vulkan-validation.sh'), encoding='utf-8') as f:
        script = f.read()
    version, wanted = (re.search(rf'^{name}=(\S+)$', script, re.MULTILINE).group(1) for name in ('version', 'linux_sha'))
    name = f'vulkansdk-linux-x86_64-{version}.tar.xz'
    places = [os.path.join(r, 'out', 'local-tools', 'vulkan-validation', 'downloads', name) for r in (ROOT, main_checkout())]
    sdk = next((p for p in places if os.path.exists(p) and sha256(p) == wanted), None)
    if not sdk:
        sys.exit(f'bindings-baseline: no {name}: run scripts/get-vulkan-validation.sh linux')
    folder = os.path.join(TOOLS, 'api_dump')
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    wanted_files = {f'{version}/x86_64/lib/libVkLayer_api_dump.so', f'{version}/x86_64/share/vulkan/explicit_layer.d/VkLayer_api_dump.json'}
    with tarfile.open(sdk, 'r:xz') as tar:
        for m in tar:
            if m.name in wanted_files:
                with open(os.path.join(folder, os.path.basename(m.name)), 'wb') as f:
                    shutil.copyfileobj(tar.extractfile(m), f)
                wanted_files.remove(m.name)
                if not wanted_files:
                    break
    manifest = os.path.join(folder, 'VkLayer_api_dump.json')
    with open(manifest, encoding='utf-8') as f:
        text = f.read()
    with open(manifest, 'w', encoding='utf-8') as f:
        f.write(re.sub(r'"library_path": "[^"]*"', '"library_path": "./libVkLayer_api_dump.so"', text))
    print(f'bindings-baseline: apitrace 14.0 and api_dump {version} in {TOOLS}')


# ---- the X server and its input ----


class Xvfb:
    """A server on a display no other one holds. Its number is given: -displayfd finds none where
    /tmp/.X11-unix is read-only, as on WSLg."""

    def __init__(self, out):
        for _ in range(10):
            number = random.randrange(600, 900)
            lock = f'/tmp/.X{number}-lock'
            if os.path.exists(lock):
                continue
            self.name = f':{number}'
            with open(os.path.join(out, 'xvfb.log'), 'w') as log:
                self.process = subprocess.Popen(['Xvfb', self.name, '-screen', '0', '1280x720x24', '-nolisten', 'tcp'], stdout=log, stderr=log)
            for _ in range(100):
                if self.process.poll() is not None:
                    break
                if self.ready(lock):
                    return
                time.sleep(0.1)
            self.stop()
        sys.exit(f'bindings-baseline: no Xvfb started ({out}/xvfb.log)')

    def ready(self, lock):
        try:
            with open(lock, encoding='ascii') as f:
                if int(f.read()) != self.process.pid:
                    return False
        except (OSError, ValueError):
            return False
        x = ctypes.CDLL('libX11.so.6')
        x.XOpenDisplay.restype, x.XOpenDisplay.argtypes = ctypes.c_void_p, [ctypes.c_char_p]
        x.XCloseDisplay.argtypes = [ctypes.c_void_p]
        display = x.XOpenDisplay(self.name.encode())
        if display:
            x.XCloseDisplay(display)
        return bool(display)

    def stop(self):
        self.process.terminate()
        self.process.wait()


class Input:
    """The largest window of the display, driven as a user and a window manager would."""

    def __init__(self, display):
        p, ul, ui, i = ctypes.c_void_p, ctypes.c_ulong, ctypes.c_uint, ctypes.c_int
        x, t = ctypes.CDLL('libX11.so.6'), ctypes.CDLL('libXtst.so.6')
        x.XOpenDisplay.restype, x.XOpenDisplay.argtypes = p, [ctypes.c_char_p]
        x.XDefaultRootWindow.restype, x.XDefaultRootWindow.argtypes = ul, [p]
        x.XQueryTree.argtypes = [p, ul, p, p, p, p]
        x.XGetGeometry.argtypes = [p, ul] + [p] * 7
        x.XSetInputFocus.argtypes = [p, ul, i, ul]
        x.XStringToKeysym.restype, x.XStringToKeysym.argtypes = ul, [ctypes.c_char_p]
        x.XKeysymToKeycode.argtypes = [p, ul]
        x.XMoveWindow.argtypes = [p, ul, i, i]
        x.XResizeWindow.argtypes = [p, ul, ui, ui]
        x.XSync.argtypes = [p, i]
        t.XTestFakeKeyEvent.argtypes = [p, ui, i, ul]
        t.XTestFakeButtonEvent.argtypes = [p, ui, i, ul]
        t.XTestFakeMotionEvent.argtypes = [p, i, i, i, ul]
        self.x, self.t = x, t
        self.display = x.XOpenDisplay(display.encode())
        self.root = x.XDefaultRootWindow(self.display)
        root, parent, children, count = ul(), ul(), ctypes.POINTER(ul)(), ui()
        x.XQueryTree(self.display, self.root, *(ctypes.byref(v) for v in (root, parent, children, count)))
        windows = []
        for n in range(count.value):
            left, top, width, height, border, depth = i(), i(), ui(), ui(), ui(), ui()
            if x.XGetGeometry(self.display, children[n], *(ctypes.byref(v) for v in (root, left, top, width, height, border, depth))):
                windows.append((width.value * height.value, children[n], left.value, top.value))
        _, self.window, self.left, self.top = max(windows)

    def settle(self):
        self.x.XSync(self.display, 0)
        time.sleep(0.4)  # several frames: each step's events are one poll's or more, in order

    def key(self, name):
        code = self.x.XKeysymToKeycode(self.display, self.x.XStringToKeysym(name.encode()))
        for down in (1, 0):
            self.t.XTestFakeKeyEvent(self.display, code, down, 0)
            self.x.XSync(self.display, 0)
            time.sleep(0.05)
        self.settle()

    def button(self, number):
        for down in (1, 0):
            self.t.XTestFakeButtonEvent(self.display, number, down, 0)
        self.settle()

    def pointer(self, left, top):
        self.t.XTestFakeMotionEvent(self.display, -1, self.left + left, self.top + top, 0)
        self.settle()

    def play(self):
        x, d, w = self.x, self.display, self.window
        x.XSetInputFocus(d, w, 2, 0)
        self.settle()
        # The window's top left corner, where the menu has nothing to press.
        self.pointer(5, 5)
        self.pointer(7, 9)
        for name in ('a', 'Shift_L', '1', 'Left', 'F5', 'Tab', 'KP_5', 'period'):
            self.key(name)
        for number in (1, 2, 3, 4, 5, 6, 7, 8):  # left, middle, right, wheel up, down, left, right, back
            self.button(number)
        x.XMoveWindow(d, w, 40, 30)
        self.settle()
        x.XResizeWindow(d, w, 900, 500)
        self.settle()
        x.XSetInputFocus(d, self.root, 2, 0)
        self.settle()
        x.XSetInputFocus(d, w, 2, 0)
        self.settle()


# ---- run ----


def setting(name):
    env = os.path.join(main_checkout(), 'out', 'local-tools', 'qa.env')
    with open(env, encoding='utf-8') as f:
        for line in f:
            if line.startswith(name + '='):
                return line.strip().split('=', 1)[1].replace('$root', main_checkout()).replace('$HOME', os.path.expanduser('~'))
    sys.exit(f'bindings-baseline: no {name} in {env}')


def environment(display, home, **more):
    env = {k: v for k, v in os.environ.items() if k not in ('WAYLAND_DISPLAY', 'XAUTHORITY')}
    env.update(
        DISPLAY=display,
        XDG_CONFIG_HOME=os.path.join(home, 'config'),
        XDG_CACHE_HOME=os.path.join(home, 'cache'),
        GALLIUM_DRIVER='llvmpipe',
        LP_NUM_THREADS='4',
        ONI_HOST_NO_DIALOG='1',
        ONI_MOONO_CRASH_DIALOG='off',
        ONI_UPDATE_RELEASES_URL='none',
        ONI_FIXED_FRAME_SECONDS='0.016666668',
        **more,
    )
    dotnet = os.path.expanduser('~/.dotnet')  # as scripts/env.sh
    if os.path.exists(os.path.join(dotnet, 'dotnet')):
        env['DOTNET_ROOT'] = dotnet
    return env


def start(args, home, log, extra, env, player=None):
    for folder in ('config', 'cache'):
        os.makedirs(os.path.join(home, folder), exist_ok=True)
    command = [
        os.path.join(ROOT, 'scripts', 'contain.sh'),
        player or args.player,
        '--game',
        args.game,
        '--renderer',
        args.renderer,
        '--log',
        log,
    ]
    command += ['--game-tweak', 'none', '--splash', 'none', '--log-paths', 'full', '--native-override', 'steam_api=' + args.steam, *extra]
    with open(log + '.stdout', 'w') as sink:
        return subprocess.Popen(command, env=env, stdout=sink, stderr=subprocess.STDOUT)


def traced(args, calls, libraries=('libstb', 'libshaderc_shared', 'libvma', 'libglfw')):
    """A copy of the player (hard links) in which these libraries are the stand-ins that write each
    call down in `calls`, the libraries themselves beside them."""
    sources = [
        'tools/LibraryCallTrace/trace.cpp',
        'tools/CHeaderCheckGen/headers.sh',
        'src/OniMoono.NativeLibs/sources.sh',
        'scripts/build-library-call-trace.sh',
    ]
    key = hashlib.sha256(''.join(sha256(os.path.join(ROOT, s)) for s in sources).encode()).hexdigest()[:16]
    stand_ins = os.path.join(TOOLS, 'library-call-trace-' + key)
    if not os.path.isdir(stand_ins):
        subprocess.run([os.path.join(ROOT, 'scripts', 'build-library-call-trace.sh'), stand_ins], check=True)
    copy = os.path.join(args.out, 'player')
    folder = os.path.dirname(os.path.realpath(args.player))
    subprocess.run(['cp', '-al', folder, copy], check=True)
    # Beside the player; in runtimes/, those of a build that took them from BRUTAL's packages.
    natives = os.path.join(copy, 'runtimes', 'linux-x64', 'native')
    if not os.path.isdir(natives):
        natives = copy
    for library in libraries:
        os.rename(os.path.join(natives, library + '.so'), os.path.join(natives, library + '.real.so'))
        shutil.copy(os.path.join(stand_ins, library + '.so'), natives)
    os.makedirs(calls)
    return os.path.join(copy, os.path.basename(args.player)), stand_ins


def validation():
    """The folder of the Khronos validation layer that get-vulkan-validation.sh keeps."""
    folders = [os.path.join(r, 'out', 'local-tools', 'vulkan-validation', 'linux') for r in (ROOT, main_checkout())]
    folder = next((f for f in folders if os.path.exists(os.path.join(f, 'libVkLayer_khronos_validation.so'))), None)
    return folder or sys.exit('bindings-baseline: no validation layer: run scripts/get-vulkan-validation.sh linux')


def validation_messages(log):
    """What the validation layer said in a log: each message once, without handles, addresses and
    the frame. The log has to say that the layer is on."""
    with open(log, encoding='utf-8', errors='replace') as f:
        text = f.read()
    if 'vulkan: Khronos validation layer on' not in text:
        sys.exit(f'bindings-baseline: the validation layer was not on ({log})')
    found = re.findall(r'^(?:\[engine\] )?vulkan validation (\w+) \(frame -?\d+, #\d+\): (.*)$', text, re.M)
    return sorted({f'{kind}: ' + re.sub(r'0x[0-9a-fA-F]+', '#', message) for kind, message in found})


def scenes(args, display):
    os.makedirs(os.path.join(args.out, 'raw'))
    raw = os.path.join(args.out, 'raw', 'calls.trace' if args.renderer == 'opengl' else 'calls.txt')
    if args.renderer == 'opengl':
        wrapper = os.path.join(TOOLS, 'apitrace', 'lib', 'apitrace', 'wrappers', 'glxtrace.so')
        # llvmpipe's answer to this extension is another number in each run, and picks what the
        # host asks next (GlDevice.QueryVideoMemoryMB).
        recorder = {'LD_PRELOAD': wrapper, 'TRACE_FILE': raw, 'MESA_EXTENSION_OVERRIDE': '-GL_NVX_gpu_memory_info'}
    else:
        layer = os.path.join(TOOLS, 'api_dump')
        recorder = {
            'VK_ADD_LAYER_PATH': layer,
            'VK_INSTANCE_LAYERS': 'VK_LAYER_LUNARG_api_dump',
            'VK_APIDUMP_LOG_FILENAME': raw,
            'VK_APIDUMP_OUTPUT_FORMAT': 'text',
            'VK_APIDUMP_DETAILED': 'true',
            'VK_APIDUMP_FLUSH': 'false',
        }
        wrapper = os.path.join(layer, 'libVkLayer_api_dump.so')
    if not os.path.exists(wrapper):
        sys.exit('bindings-baseline: no call recorders: run scripts/bindings-baseline.py fetch')
    home = os.path.join(args.out, 'scenes-home')
    pictures = os.path.join(args.out, 'scenes')
    log = os.path.join(args.out, 'scenes.log')
    # Validation of the GL code's, for the calls it makes.
    recorder.update(ONI_VERIFY_PARTIAL_UPLOADS='1', ONI_VERIFY_BINDLESS='1')
    # Work made ahead runs whenever the device's thread is idle: no two runs' order.
    recorder['ONI_AHEAD_OF_USE'] = '0'
    recorder.update(args.env)
    recorder['LIBRARY_CALL_TRACE'] = os.path.join(args.out, 'library-calls')
    player, stand_ins = traced(args, recorder['LIBRARY_CALL_TRACE'])
    if args.renderer == 'vulkan':
        # What api_dump leaves out: shader code and the data of pushed descriptors.
        recorder['VK_ADD_LAYER_PATH'] += ':' + stand_ins + (':' + validation() if args.validation else '')
        recorder['VK_INSTANCE_LAYERS'] += ':VK_LAYER_ONIMOONO_vulkan_data'
    code = start(args, home, log, ['--device-scenes', pictures, '--call-scenes', '--gl-debug'], environment(display, home, **recorder), player).wait(600)
    with open(log + '.stdout', encoding='utf-8', errors='replace') as f:
        print(''.join(line for line in f if line.startswith(('device scenes', '  FAIL'))), end='')
    if not os.path.exists(raw) or code:
        sys.exit(f'bindings-baseline: the device scenes ended with {code}{"" if os.path.exists(raw) else ", nothing recorded"} ({log}.stdout)')
    if args.renderer == 'opengl':
        dump = subprocess.run(
            [
                os.path.join(TOOLS, 'apitrace', 'bin', 'apitrace'),
                'dump',
                '--color=never',
                '--thread-ids=yes',
                '--call-nos=no',
                '--multiline=no',
                '--verbose',
                raw,
            ],
            capture_output=True,
            text=True,
            errors='replace',
            check=True,
        ).stdout
        names, threads = opengl_calls(dump)
        with open(os.path.join(args.out, 'lookups.txt'), 'w', encoding='utf-8') as f:
            f.write(''.join(n + '\n' for n in names))
    else:
        with open(raw, encoding='utf-8', errors='replace') as f:
            threads = vulkan_calls(f)
    shutil.rmtree(os.path.join(args.out, 'player'))
    for path in glob.glob(os.path.join(glob.escape(recorder['LIBRARY_CALL_TRACE']), 'glfw-*.txt')):
        calls = glfw_kept(path, written=True)
        with open(path, 'w', encoding='utf-8') as f:
            f.writelines(c + '\n' for c in calls)
    folder = os.path.join(args.out, 'calls')
    os.makedirs(folder)
    for n, calls in enumerate(threads):
        with open(os.path.join(folder, f'{n}.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(calls) + '\n')
    print(f'scenes: {sum(len(t) for t in threads)} calls on {len(threads)} threads')


def opengl_calls(dump):
    """apitrace's dump as the lookups by name (lookups.txt) and the calls by thread, in the order
    the threads first call, a line a call. What differs between any two runs is out:
    - a fence is named by the thread that made it and its number there (freed ones' addresses come
      again), a GLX display, configuration or context by its first use on the thread, any other
      address by nothing;
    - whether a fence waited for was done before or meanwhile;
    - when a query is ready and what time it gives: its reads are the thread's last lines, each
      once, and asking before it was ready is left out;
    - the lookups, each name once with whether it was found: how often and when a name is looked
      up is the binding's affair."""
    calls = []  # [thread, call], in the trace's order
    for line in dump.splitlines():
        if m := re.match(r'(?:\d+ )?@(\d+) (.*)', line):
            calls.append([m.group(1), m.group(2)])
        elif calls and line:
            calls[-1][1] += '\n' + line  # (a shader's source)
    found, fences, made, glx, threads, reads = {}, {}, {}, {}, {}, {}
    address = re.compile(r'0x[0-9a-fA-F]{9,16}\b')  # (a shorter one is an offset in a buffer)
    for thread, call in calls:
        if m := re.match(r'glXGetProcAddress(?:ARB)?\(procName = "(\w+)"\) = (.*)$', call):
            found[m.group(1)] = 'not found' if m.group(2) == 'NULL' else 'found'
            continue
        if call.startswith('glX'):
            names = glx.setdefault(thread, {})
            call = address.sub(lambda m, names=names: names.setdefault(m.group(0), f'#{len(names) + 1}'), call)
        else:
            if m := re.match(r'glFenceSync\(.* = (0x[0-9a-fA-F]+)$', call):
                made[thread] = made.get(thread, 0) + 1
                fences[m.group(1)] = f'fence {thread}.{made[thread]}'
            if call.startswith('glGetQueryObject'):
                if not call.endswith('GL_QUERY_RESULT_AVAILABLE, params = &0)'):
                    reads.setdefault(thread, set()).add(re.sub(r'(GL_QUERY_RESULT, params = )&\d+', r'\1(a time)', call))
                continue
            call = re.sub(r'^(glClientWaitSync\(.*\) = )GL_(?:ALREADY_SIGNALED|CONDITION_SATISFIED)$', r'\1(done)', call)
            call = address.sub(lambda m: fences.get(m.group(0), '#'), call)
        threads.setdefault(thread, []).append(call)
    for thread, lines in reads.items():
        threads.setdefault(thread, []).extend(sorted(lines))
    return [f'{name} {found[name]}' for name in sorted(found)], list(threads.values())


def vulkan_calls(lines):
    """api_dump's text by thread: a call with its parameters is one entry. What differs between any
    two runs is out: a handle is named by the thread that got it and its number there (freed
    values come again), an address by nothing, its contents being below it."""
    calls = []  # (thread, lines), in the order the layer let them through
    for line in lines:
        line = line.rstrip()
        if m := re.match(r'Thread (\d+), Frame \d+', line):
            calls.append((int(m.group(1)), []))
        elif calls and line:
            calls[-1][1].append(line)
    names, given, threads = {}, {}, {}
    for thread, call in calls:
        makes = call[0].startswith(('vkCreate', 'vkAllocate'))
        for i, line in enumerate(call):
            m = re.match(r'( *)(\S+: +)(.*?)( = )(0x[0-9a-fA-F]{4,16})(:?)$', line)
            if not m:
                call[i] = re.sub(r'(heapUsage\[\d+\]: +VkDeviceSize = )\d+', r'\1(in use)', re.sub(r'0x[0-9a-fA-F]{9,16}\b', '#', line))
                continue
            indent, field, kind, equals, value, end = m.groups()
            below = i + 1 < len(call) and len(call[i + 1]) - len(call[i + 1].lstrip()) > len(indent)
            if not re.fullmatch(r'(const )?Vk\w+\*?', kind) or kind.endswith('*') and below or end:
                if len(value) > 10:  # else a mask or a number in hexadecimal
                    call[i] = indent + field + kind + equals + '#' + end
                continue
            if value not in names or makes and re.match(r'p[A-Z]', field):
                given[thread] = given.get(thread, 0) + 1
                names[value] = f'#{thread}.{given[thread]}'
            call[i] = indent + field + kind + equals + names[value]
        threads.setdefault(thread, []).append('\n'.join(call))
    return list(threads.values())


# What the player asks of GLFW every frame, however many there are.
EVERY_FRAME = ('glfwPollEvents', 'glfwSwapBuffers', 'glfwGetCursorPos')


def menu(args, display, part, extra):
    """The game with GLFW's calls recorded, started up to its main menu's picture at MENU_FRAME."""
    home = os.path.join(args.out, part + '-home')
    log = os.path.join(args.out, part + '.log')
    raw = os.path.join(args.out, 'raw', part)
    # (The driver's memory: as in `scenes`.)
    more = {'MESA_EXTENSION_OVERRIDE': '-GL_NVX_gpu_memory_info'} if args.renderer == 'opengl' else {}
    env = environment(display, home, **more, ONI_TEST_INPUT_TRACE='1', ONI_PRESENT_TRACE='1', ONI_NO_CONTENT='0', LIBRARY_CALL_TRACE=raw)
    if args.validation:
        env['VK_ADD_LAYER_PATH'] = validation()
    profile = os.path.join(home, 'config', 'unity3d', 'Klei', 'Oxygen Not Included')
    os.makedirs(os.path.join(profile, 'Agreements', 'OxygenNotIncluded'))
    with open(os.path.join(profile, 'Agreements', 'OxygenNotIncluded', 'kprivacyprefs.yaml'), 'w') as f:
        f.write('disableDataCollection: true\n')
    with open(os.path.join(profile, 'kplayerprefs.yaml'), 'w') as f:
        f.write('strings: {}\nints:\n  ResolutionWidth: 960\n  ResolutionHeight: 540\n  FullScreen: 0\nfloats:\n  Volume_Master: 0\n')
    size = ['-screen-width', '960', '-screen-height', '540', '-screen-fullscreen', '0']
    player, _ = traced(args, raw, ['libglfw'])
    return start(args, home, log, ['--no-tweaks-menu', *extra, *size], env, player), log


def events(args, log, first, parts):
    """The log's events from line `first` on, each kind in its file: {file: (mark, pattern)}."""
    with open(log, encoding='utf-8', errors='replace') as f:
        lines = f.read().splitlines()[first:]
    for name, mark in parts.items():
        found = [line.split(mark, 1)[1] for line in lines if mark in line]
        if name.startswith('window'):
            # The window's own events, without the frame each came in.
            found = [m.group(1) for e in found if (m := re.match(r'frame \d+: (window .*)', e))]
        with open(os.path.join(args.out, name + '.txt'), 'w', encoding='utf-8') as f:
            f.write(''.join(e + '\n' for e in found))
        print(f'{name}: {len(found)} events')


def glfw_kept(path, written):
    """The calls of GLFW in a file but for those of every frame; `written`: with what GLFW wrote
    to the addresses given."""
    with open(path, encoding='utf-8', errors='replace') as f:
        calls = [line.rstrip('\n') for line in f if line.strip().split('(')[0] not in EVERY_FRAME]
    return [c if written else c.split(' gave ')[0] for c in calls]


def glfw_calls(args, part):
    """GLFW's calls of a part, but for those of every frame, and without what GLFW wrote to the
    addresses given: a size read right after a change is the X server's old one or its new one."""
    shutil.rmtree(os.path.join(args.out, 'player'))
    folder = os.path.join(args.out, 'glfw-calls')
    os.makedirs(folder, exist_ok=True)
    for path in sorted(glob.glob(os.path.join(glob.escape(args.out), 'raw', part, 'glfw-*.txt'))):
        calls = glfw_kept(path, written=False)
        number = os.path.basename(path)[len('glfw-') :]
        with open(os.path.join(folder, f'{part}-{number}'), 'w', encoding='utf-8') as f:
            f.writelines(c + '\n' for c in calls)
        print(f'{part}: {len(calls)} calls of GLFW on thread {number[:-4]}')


def game(args, display):
    picture = os.path.join(args.out, 'menu.png')
    player, log = menu(args, display, 'game', ['--capture', f'{MENU_FRAME}:{picture}'])
    try:
        deadline = time.monotonic() + 420
        while not (os.path.exists(picture) and os.path.getsize(picture)):
            if player.poll() is not None or time.monotonic() > deadline:
                sys.exit(f'bindings-baseline: no picture of the menu ({log})')
            time.sleep(0.5)
        time.sleep(2)
        with open(log, encoding='utf-8', errors='replace') as f:
            before = len(f.read().splitlines())
        Input(display).play()
        time.sleep(1)
    finally:
        if player.poll() is None:
            player.send_signal(signal.SIGTERM)
            try:
                player.wait(60)
            except subprocess.TimeoutExpired:
                player.kill()
                player.wait()
    events(args, log, before, {'input': 'input trace: ', 'window': 'present trace: '})
    glfw_calls(args, 'game')


# The window's sizes and modes, one after the other (`--input FRAME:resize:...`, MODE_FRAMES apart).
MODES = [
    '1000,600',
    '1280,720,borderless',
    '900,500',
    '1280,720,exclusive',
    '800,600,exclusive',
    '960,540',
    '960,540,maximized',
    '1024,576',
    '1280,720,borderless',
    '1280,720,exclusive',
    '1280,720,maximized',
    '1280,720,borderless',
    '640,480',
]
MODE_FRAMES = 60


def modes(args, display):
    manager_log = os.path.join(args.out, 'wm.txt')
    manager = subprocess.Popen([sys.executable, '-I', os.path.join(ROOT, 'scripts', 'e2e-wm.py'), display, manager_log])
    try:
        deadline = time.monotonic() + 20
        while not (os.path.exists(manager_log) and os.path.getsize(manager_log)):
            if manager.poll() is not None or time.monotonic() > deadline:
                sys.exit('bindings-baseline: the window manager did not start')
            time.sleep(0.1)
        steps = [a for n, m in enumerate(MODES) for a in ('--input', f'{MENU_FRAME + n * MODE_FRAMES}:resize:{m}')]
        player, log = menu(args, display, 'modes', [*steps, '--frames', str(MENU_FRAME + len(MODES) * MODE_FRAMES)])
        code = player.wait(600)
        if code:
            sys.exit(f'bindings-baseline: the game ended with {code} ({log})')
    finally:
        manager.terminate()
        manager.wait()
    os.rename(manager_log, os.path.join(args.out, 'wm.log'))
    events(args, log, 0, {'window-modes': 'present trace: '})
    glfw_calls(args, 'modes')


def perf(args):
    args.out = os.path.abspath(args.out)
    os.makedirs(args.out, exist_ok=True)
    # Nothing of an earlier launch to take for this one's.
    launch = os.path.join(args.out, 'run')
    shutil.rmtree(launch, ignore_errors=True)
    server = Xvfb(args.out)
    env = environment(server.name, os.path.join(args.out, 'unused'))
    del env['ONI_FIXED_FRAME_SECONDS']
    env.update(SPREAD_GAME=args.game, SPREAD_STEAM=args.steam, SPREAD_PROBE=os.path.join(main_checkout(), 'out', 'bin', 'PerfProbe', 'release'))
    save = args.save or os.path.join(main_checkout(), 'tests', 'e2e', 'fixtures', 'early-base.sav')
    command = [sys.executable, os.path.join(ROOT, 'scripts', 'perf-spread.py'), 'run', ROOT, launch, '--label', args.label]
    command += ['--save', save, '--window', '300', '--pause-windows', '3', '--run-windows', '3', '--timeout', '780', '--host-args=--renderer ' + args.renderer]
    try:
        subprocess.run(command, env=env)
    finally:
        server.stop()
    # Its exit code asks for the first window too, which it never counts.
    try:
        with open(os.path.join(launch, 'result.json'), encoding='utf-8') as f:
            result = json.load(f)
    except FileNotFoundError:
        sys.exit('bindings-baseline: the launch left no result')
    if result['status'] != 'ok' or len(result['windows']) < 5:
        sys.exit(f"bindings-baseline: the launch {result['status']}, {len(result['windows'])} windows")


def build(player, logs):
    """The build recorded: the commit its logs name, which it was built with wherever it lies now
    (for this checkout's build, with "+" and a hash of src's changes when there are some), and the
    SHA-256 of each of the player's libraries."""
    commits = set()
    for log in logs:
        with open(log, encoding='utf-8', errors='replace') as f:
            m = re.search(r'Moono starting: commit=([0-9a-f]+)', f.read())
        if not m:
            sys.exit(f'bindings-baseline: {log} names no commit')
        commits.add(m.group(1))
    if len(commits) != 1:
        sys.exit(f'bindings-baseline: the logs name several builds: {", ".join(sorted(commits))}')
    (commit,) = commits
    folder = os.path.dirname(os.path.realpath(player))
    if folder.startswith(os.path.join(os.path.realpath(ROOT), 'out', 'bin') + os.sep):
        changes = subprocess.run(['git', '-C', ROOT, 'diff', 'HEAD', '--', ':/src'], capture_output=True, text=True, check=True).stdout
        if changes:
            commit += '+' + hashlib.sha256(changes.encode()).hexdigest()[:12]
    natives = os.path.join('runtimes', 'linux-x64', 'native')
    names = [f for f in sorted(os.listdir(folder)) if f == os.path.basename(player) or f.endswith(('.dll', '.so')) or '.so.' in f]
    if os.path.isdir(os.path.join(folder, natives)):
        names += [os.path.join(natives, f) for f in sorted(os.listdir(os.path.join(folder, natives)))]
    return {'commit': commit, 'files': {f: sha256(os.path.join(folder, f)) for f in names}}


def recording(folder):
    try:
        with open(os.path.join(folder, 'recording.json'), encoding='utf-8') as f:
            return json.load(f)
    except FileNotFoundError:
        sys.exit(f'bindings-baseline: {folder} has no recording.json: record it again')


def describe(r):
    whole = hashlib.sha256(json.dumps(r['files'], sort_keys=True).encode()).hexdigest()
    return f"commit {r['commit']}, {len(r['files'])} files with SHA-256 {whole[:16]}, {r['renderer']}{''.join(f' {k}={v}' for k, v in r['env'].items())}, {' and '.join(r['parts'])}"


def incomplete(folder):
    """What a recording lacks of its parts: a file missing or empty."""
    r = recording(folder)
    wanted = []
    if 'scenes' in r['parts']:
        wanted += ['calls/*.txt', 'library-calls/*.txt', 'scenes/*.png'] + (
            ['lookups.txt'] if r['renderer'] == 'opengl' else ['library-calls/vulkan-data-*.txt']
        )
    if r.get('validation'):
        wanted.append('validation.txt')
    if 'game' in r['parts']:
        wanted += ['menu.png', 'input.txt', 'window.txt', 'glfw-calls/game-*.txt']
    if 'modes' in r['parts']:
        wanted += ['window-modes.txt', 'glfw-calls/modes-*.txt']
    missing = [] if wanted else ['no parts']
    for pattern in wanted:
        paths = glob.glob(os.path.join(glob.escape(folder), pattern))
        if not paths:
            missing.append('no ' + pattern)
        missing += [os.path.relpath(p, folder) + ' is empty' for p in paths if not os.path.getsize(p)]
    return missing


def run(args):
    args.out = os.path.abspath(args.out)
    shutil.rmtree(args.out, ignore_errors=True)
    os.makedirs(args.out)
    parts = [p for p in ('scenes', 'game', 'modes') if args.only in (None, p)]
    server = Xvfb(args.out)
    try:
        for part in parts:
            {'scenes': scenes, 'game': game, 'modes': modes}[part](args, server.name)
    finally:
        server.stop()
    if args.validation:
        messages = [f'{p} {m}' for p in parts for m in validation_messages(os.path.join(args.out, p + '.log'))]
        with open(os.path.join(args.out, 'validation.txt'), 'w', encoding='utf-8') as f:
            f.write(''.join(m + '\n' for m in ['the layer was on', *messages]))
        print(f'validation: {len(messages)} messages')
    built = build(args.player, [os.path.join(args.out, p + '.log') for p in parts])
    with open(os.path.join(args.out, 'recording.json'), 'w', encoding='utf-8') as f:
        json.dump({'parts': parts, 'renderer': args.renderer, 'env': args.env, 'validation': args.validation, **built}, f, indent=1)
    if missing := incomplete(args.out):
        sys.exit(f'bindings-baseline: the recording is not whole: {", ".join(missing)}')
    print('recorded: ' + describe(recording(args.out)))


# ---- compare ----


GLFW_PARTS = 'library-calls/glfw-*.txt', 'glfw-calls/*.txt'

# What a change to the bindings is meant to change, by the name given to `compare --expect`: the
# part, the sign (- for a line only A has, + for one only B has), what the line is, how many (a
# name: that file beside this one lists the names, one a line, that the {} of the line stands for),
# and why. Each must be there exactly as often as it says; any other difference fails.
# 'gone' instead of a sign: calls of which A has any number, in the parts the pattern names, and B
# none at all.
EXPECTED = {
    # Stage 1 of docs/research/own-bindings.md. glad loads twice, natively and from C#: 699 names
    # each time. Our loader asks for the 142 functions we call, once.
    # (glFinish isn't listed: our GlDevice looks it up itself.)
    'glad-gone': [
        ('lookups.txt', '-', r'{} found', 'bindings-baseline.glad-gone.txt', 'functions nothing of ours calls'),
        ('calls/0.txt', '-', r'glGetString\(name = GL_VERSION\) = ".*"', 1, 'asked twice by glad; ours asks once, for a context'),
        ('calls/0.txt', '-', r'glGetIntegerv\(pname = GL_NUM_EXTENSIONS, params = &\d+\)', 1, "glad's list of extensions, which nothing of ours reads"),
        ('calls/0.txt', '-', r'glGetStringi\(name = GL_EXTENSIONS, index = \d+\) = ".*"', 236, 'the same'),
    ],
    # Stage 3. BRUTAL's instance object lists the GPUs itself, and reads each one's properties, before
    # our VkContext does. Ours lists them where VkContext asks.
    'gpus-listed-once': [
        (
            'calls/0.txt',
            'repeat',
            ['vkEnumeratePhysicalDevices', 'vkEnumeratePhysicalDevices', 'vkGetPhysicalDeviceProperties', 'vkGetPhysicalDeviceProperties2'] * 2,
            None,
            'the same questions, asked a second time in a row',
        ),
    ],
    # Stage 4. BRUTAL's window reads and hears of more than we use.
    'glfw-unused': [
        (part, 'gone', line, None, why)
        for part in GLFW_PARTS
        for line, why in (
            (r'glfwGetWindow(Title|Opacity|UserPointer)\(#[\d.]+\) = .*', 'state of a window that nothing of ours reads'),
            (r'glfwWindowShouldClose\(#[\d.]+\) = .*', 'the same'),
            (r'glfwGetWindowAttrib\(#[\d.]+, 131074\) = .*', 'the same (GLFW_ICONIFIED)'),
            (r'glfwSet(ScrollDetail|TrackpadZoom|TrackpadRotate|Drop|CharMods)Callback\(#[\d.]+, set\) = null', 'events nothing of ours hears'),
            (r'glfwSetCharCallback\(#[\d.]+, set\) = set', "our own character callback in the place of BRUTAL's, which cut characters to 16 bits"),
        )
    ],
}


def without_repeat(one, two, calls):
    """`one` without the run of lines that `two` lacks, if the run says again what is right before it
    and is of these calls; else None."""
    size = len(one) - len(two)
    at = next((i for i, (a, b) in enumerate(zip(one, two)) if a != b), len(two))
    run = one[at : at + size]
    # (Where a repeat's first lines are also what follows it, the first difference is further on.)
    while size > 0 and at > 0 and one[at - 1] == run[-1] and [r.split('(')[0] for r in run if r.startswith('vk')] != calls:
        at -= 1
        run = one[at : at + size]
    if size <= 0 or [r.split('(')[0] for r in run if r.startswith('vk')] != calls or run != one[max(0, at - size) : at]:
        return None
    return one[:at] + one[at + size :]


def compare_text(name, a, b, expected=(), most=12):
    """Two files' lines: equal but for what is expected, or how many differ, and the first ones."""
    with open(a, encoding='utf-8') as f, open(b, encoding='utf-8') as g:
        one, two = f.read().splitlines(), g.read().splitlines()
    same = True
    for part, kind, calls, _, why in [e for e in expected if e[0] == name and e[1] == 'repeat']:
        once = without_repeat(one, two, calls)
        print(f'{name}: {"" if once else "NOT THERE: "}{len(calls)} calls fewer ({why})')
        one, same = once or one, same and once is not None
    for part, kind, call, _, why in [e for e in expected if e[1] == 'gone' and fnmatch.fnmatch(name, e[0])]:
        left = [c for c in one if not re.fullmatch(call, c.strip())]
        still = sum(1 for c in two if re.fullmatch(call, c.strip()))
        print(f'{name}: {len(one) - len(left)} gone, {still} still there: {call} ({why})')
        one, same = left, same and not still
    changes = [d for d in difflib.unified_diff(one, two, lineterm='', n=0) if d[:1] in '+-' and d[:3] not in ('+++', '---')]
    for part, sign, line, count, why in expected:
        if part != name or sign in ('repeat', 'gone'):
            continue
        missing = []
        if isinstance(count, str):
            with open(os.path.join(ROOT, 'scripts', count), encoding='utf-8') as f:
                wanted = {sign + line.replace('{}', n) for n in f.read().split()}
            meant, count = [c for c in changes if c in wanted], len(wanted)
            missing = sorted(wanted - set(meant))
        else:
            meant = [c for c in changes if c[0] == sign and re.fullmatch(line, c[1:])]
        changes = [c for c in changes if c not in meant]
        if len(meant) != count:
            same = False
        print(f'{name}: {len(meant)} of the {count} expected {sign}{line} ({why})')
        for m in missing[:most]:
            print(f'    not there: {m}')
    if not changes:
        print(f'{name}: {"the same" if one == two else "else the same"} ({len(one)} lines)')
        return same
    print(f'{name}: DIFFERENT ({len(changes)} of {len(one)} and {len(two)} lines)')
    for change in changes[:most]:
        print('    ' + change[:200])
    return False


def compare_pictures(name, a, b):
    import numpy as np
    from PIL import Image

    one, two = (np.asarray(Image.open(io.BytesIO(open(p, 'rb').read())).convert('RGBA')).astype(int) for p in (a, b))  # noqa: SIM115
    if one.shape != two.shape:
        print(f'{name}: DIFFERENT sizes ({one.shape} and {two.shape})')
        return False
    apart = np.abs(one - two).max(axis=2)
    if not apart.any():
        print(f'{name}: the same pixels')
        return True
    print(f'{name}: DIFFERENT ({np.count_nonzero(apart)} of {apart.size} pixels, by at most {apart.max()})')
    return False


def compare(a, b, expect):
    same = True
    for name, folder in (('A', a), ('B', b)):
        print(f'{name}: {describe(recording(folder))}')
        if missing := incomplete(folder):
            print(f'{name} is not a whole recording: {", ".join(missing)}')
            same = False
    one, two = recording(a), recording(b)
    changed = sorted(f for f in one['files'].keys() | two['files'].keys() if one['files'].get(f) != two['files'].get(f))
    print(f'the builds differ in {", ".join(changed)}' if changed else 'one build, recorded twice')

    def files(folder):
        found = []
        for sub in ('calls', 'library-calls', 'glfw-calls', 'scenes', '.'):
            path = os.path.join(folder, sub)
            if os.path.isdir(path):
                found += [os.path.normpath(os.path.join(sub, f)) for f in sorted(os.listdir(path)) if f.endswith(('.txt', '.png')) and f != 'menu.png']
        return found

    parts, others = files(a), files(b)
    if parts != others or any(one[k] != two[k] for k in ('parts', 'renderer', 'env')):
        print(f'DIFFERENT parts: only in {a}: {sorted(set(parts) - set(others))}; only in {b}: {sorted(set(others) - set(parts))}')
        same = False
    for name in parts:
        if name in others:
            one, two = os.path.join(a, name), os.path.join(b, name)
            same &= compare_pictures(name, one, two) if name.endswith('.png') else compare_text(name, one, two, EXPECTED[expect] if expect else ())
    print('the same' if same else 'DIFFERENT')
    return 0 if same else 1


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('fetch')
    r = commands.add_parser('run')
    r.add_argument('out')
    r.add_argument('--renderer', choices=['opengl', 'vulkan'], default='opengl')
    r.add_argument('--only', choices=['scenes', 'game', 'modes'])
    r.add_argument('--player', default=os.path.join(ROOT, 'out', 'bin', 'OniMoono.Host', 'release', 'OniMoono'))
    r.add_argument('--validation', action='store_true', help="with Vulkan's validation layer; its messages go to validation.txt")
    r.add_argument('--env', action='append', default=[], metavar='NAME=VALUE')
    p = commands.add_parser('perf')
    p.add_argument('out')
    p.add_argument('--label', default='A')
    p.add_argument('--renderer', choices=['opengl', 'vulkan'], default='opengl')
    p.add_argument('--save')
    for c in (r, p):
        c.add_argument('--game')
        c.add_argument('--steam')
    c = commands.add_parser('compare')
    c.add_argument('a')
    c.add_argument('b')
    c.add_argument('--expect', choices=sorted(EXPECTED), help='the differences meant (EXPECTED)')
    args = parser.parse_args()
    if args.command == 'fetch':
        fetch()
    elif args.command == 'compare':
        sys.exit(compare(args.a, args.b, args.expect))
    else:
        if not os.environ.get('RUNQ_JOB') and os.environ.get('RUNQ') != 'off':
            runq = [
                os.path.join(ROOT, 'scripts', 'runq'),
                'run',
                '--kind',
                'linux-perf' if args.command == 'perf' else 'linux-player',
                '--timeout',
                '15m',
                '--label',
                'bindings-baseline ' + args.command,
            ]
            os.execv(runq[0], [*runq, '--', sys.executable, os.path.abspath(__file__), *sys.argv[1:]])
        args.game = args.game or setting('QA_U57_GAME')
        args.steam = args.steam or setting('QA_U57_STEAM')
        if args.command == 'run':
            args.env = dict(e.split('=', 1) for e in args.env)
            if args.validation:
                if args.renderer != 'vulkan':
                    sys.exit('bindings-baseline: --validation is for --renderer vulkan')
                os.environ['ONI_VULKAN_VALIDATION'] = '1'
        (perf if args.command == 'perf' else run)(args)


if __name__ == '__main__':
    main()
