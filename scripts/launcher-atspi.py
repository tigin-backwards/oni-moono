#!/usr/bin/env python3
"""The Moono launcher read and driven through AT-SPI, as a screen reader on Linux does
(docs/LAUNCHER.md, "Screen readers"; scripts/check-launcher.sh runs it under a private session bus
and AT-SPI bus): the window's tree from the accessibility bus, its roles, names and states, and
actions through the Action, EditableText, Text and Component interfaces. Prints "ok   CHECK" or
"FAIL CHECK" for each check (and the tree as read, with --dump); exits 1 on a failure.

    scripts/launcher-atspi.py RUN_HOME_GAME_SETTINGS [--dump FILE] [--updates]

RUN_HOME_GAME_SETTINGS: the game's settings folder of the launcher's run home (mods/mods.json,
oni-moono/settings.json are checked there). Needs python3-dbus.
"""

import json
import os
import sys
import time

import dbus

ACC = 'org.a11y.atspi.Accessible'
STATE = {
    'checked': 4,
    'expandable': 9,
    'expanded': 10,
    'focusable': 11,
    'focused': 12,
    'modal': 16,
    'pressed': 20,
    'selected': 23,
    'sensitive': 24,
    'showing': 25,
}
# AT-SPI's role numbers (AtspiRole) the launcher's widgets have.
ROLES = {
    7: 'check box',
    16: 'dialog',
    23: 'frame',
    29: 'label',
    31: 'list',
    32: 'list item',
    33: 'menu',
    37: 'page tab',
    38: 'page tab list',
    43: 'push button',
    44: 'radio button',
    45: 'radio menu item',
    49: 'scroll pane',
    61: 'text',
    62: 'toggle button',
    65: 'tree',
    66: 'tree table',
    69: 'window',
    75: 'application',
    79: 'entry',
    83: 'heading',
    88: 'link',
    91: 'tree item',
    98: 'list box',
    99: 'grouping',
    116: 'static',
    130: 'switch',
}
failed = []


def check(name, ok, detail=''):
    print(('ok   ' if ok else 'FAIL ') + name + ('' if ok or not detail else f' ({detail})'), flush=True)
    if not ok:
        failed.append(name)
    return ok


class Node:
    def __init__(self, bus, name, path):
        self.bus, self.name, self.path = bus, name, path
        self.obj = bus.get_object(name, path, introspect=False)

    def iface(self, i):
        return dbus.Interface(self.obj, i)

    def prop(self, iface, p):
        return self.obj.Get(iface, p, dbus_interface='org.freedesktop.DBus.Properties')

    def label(self):
        return str(self.prop(ACC, 'Name'))

    def description(self):
        return str(self.prop(ACC, 'Description'))

    def role(self):
        # (By number: AccessKit's AT-SPI objects have no GetRoleName.)
        return ROLES.get(int(self.iface(ACC).GetRole()), 'other')

    def states(self):
        bits = self.iface(ACC).GetState()
        word = int(bits[0]) | (int(bits[1]) << 32)
        return {k for k, v in STATE.items() if word & (1 << v)}

    def children(self):
        return [Node(self.bus, str(n), str(p)) for n, p in self.iface(ACC).GetChildren()]

    def interfaces(self):
        return [str(i) for i in self.iface(ACC).GetInterfaces()]

    def act(self, index=0):
        return bool(self.iface('org.a11y.atspi.Action').DoAction(index))

    def actions(self):
        return [str(a[0]) for a in self.iface('org.a11y.atspi.Action').GetActions()]


def a11y_bus():
    session = dbus.SessionBus()
    address = dbus.Interface(session.get_object('org.a11y.Bus', '/org/a11y/bus'), 'org.a11y.Bus').GetAddress()
    return dbus.bus.BusConnection(str(address))


def find_window(bus, timeout=30):
    """The launcher's window (role frame or window, named Moono) among the registered apps."""
    end = time.time() + timeout
    while time.time() < end:
        try:
            root = Node(bus, 'org.a11y.atspi.Registry', '/org/a11y/atspi/accessible/root')
            for app in root.children():
                for w in app.children():
                    if w.label() == 'Moono' and w.role() in ('frame', 'window'):
                        return w
        except dbus.DBusException:
            pass
        time.sleep(0.5)
    return None


def walk(node, depth=0, out=None):
    """Every node under `node`: (depth, node, role, name, states)."""
    out = [] if out is None else out
    try:
        out.append((depth, node, node.role(), node.label(), node.states()))
        for c in node.children():
            walk(c, depth + 1, out)
    except dbus.DBusException:
        pass
    return out


def find(window, role=None, name=None, timeout=10, where=None):
    end = time.time() + timeout
    while True:
        for d, n, r, nm, st in walk(window):
            if (role is None or r in role) and (name is None or nm == name) and (where is None or where(n, r, nm, st)):
                return n
        if time.time() >= end:
            return None
        time.sleep(0.3)


def dump(window, path):
    with open(path, 'w') as f:
        for d, n, r, nm, st in walk(window):
            f.write('  ' * d + f'{r} "{nm}" {sorted(st)}\n')


def wait(cond, timeout=10):
    end = time.time() + timeout
    while time.time() < end:
        if cond():
            return True
        time.sleep(0.3)
    return False


BUTTON = ('push button', 'button')
TAB = ('page tab',)
SWITCH = ('toggle button', 'switch')
ENTRY = ('entry', 'text', 'password text')


def updates(window, gs, dump_path):
    """--updates: the Mods page's Updates with a sample Workshop mod (docs/LAUNCHER.md, "Paused
    mods and Manual"): the modes a radio group named Updates, In game chosen, its line as the
    description; a row's pause button named by its mod, pausing it through the API (settings.json)
    and then named Resume."""
    mods_tab = find(window, TAB, 'Mods')
    check('the Mods tab acts', mods_tab is not None and mods_tab.act())
    group = find(window, None, 'Updates', timeout=15, where=lambda n, r, nm, st: any(c.role() == 'radio button' for c in n.children()))
    check('the update modes are a group named Updates', group is not None)
    radios = {n.label(): n for d, n, r, nm, st in walk(window) if r == 'radio button' and nm in ('In game', 'Before Play', 'Manual')}
    check('In game, Before Play and Manual are radio buttons', sorted(radios) == ['Before Play', 'In game', 'Manual'], str(sorted(radios)))
    check('In game is chosen', 'In game' in radios and 'checked' in radios['In game'].states())
    if group is not None:
        check("the group's description is the mode's line", group.description().startswith('No change from the original game.'), group.description())
    pause = find(window, BUTTON, 'Pause updates for Blueprints Expanded')
    check("a Workshop row's pause button is named by its mod", pause is not None)
    settings = os.path.join(gs, 'oni-moono', 'settings.json')

    def paused():
        try:
            return json.load(open(settings)).get('pausedMods') == ['3468585385']
        except (OSError, ValueError):
            return False

    if pause is not None:
        pause.act()
        check('the pause button acts through the API (settings.json)', wait(paused))
        check('then it is named Resume', find(window, BUTTON, 'Resume updates for Blueprints Expanded') is not None)
    if dump_path:
        dump(window, dump_path + '-updates.txt')
    return 1 if failed else 0


def main():
    if len(sys.argv) < 2:
        print(__doc__.strip(), file=sys.stderr)
        return 2
    gs = sys.argv[1]
    dump_path = sys.argv[sys.argv.index('--dump') + 1] if '--dump' in sys.argv else None
    bus = a11y_bus()
    window = find_window(bus)
    if not check('the launcher window is on the accessibility bus', window is not None):
        return 1
    if '--updates' in sys.argv:
        return updates(window, gs, dump_path)
    if dump_path:
        dump(window, dump_path + '-play.txt')

    # The Play page: its buttons, the pages as tabs, the heading.
    play = find(window, BUTTON, 'Play')
    check('the Play button reads as a button named Play', play is not None)
    check('Continue and Load… are buttons', find(window, BUTTON, 'Load…') is not None)
    tab = find(window, TAB, 'Play')
    check('the pages are tabs, Play selected', tab is not None and 'selected' in tab.states())
    check("the page's heading reads", find(window, ('heading',), 'Oxygen Not Included') is not None)
    if play is not None:
        check('a button offers its action', len(play.actions()) > 0, str(play.actions()))

    # The Mods page through its tab: the rows a list's items named by their mods, each with its
    # check box, which the API turns on.
    mods_tab = find(window, TAB, 'Mods')
    check('the Mods tab acts', mods_tab is not None and mods_tab.act())
    row = find(window, ('list item',), 'My Local Mod', timeout=15)
    check('a mod reads as a list item named by its title', row is not None)
    box = None
    if row is not None:
        box = next((c for c in row.children() if c.role() == 'check box'), None)
        check('its check box is inside it, named by the mod', box is not None and box.label() == 'My Local Mod')
        parent = row.prop(ACC, 'Parent')
        check('the list item is in a list', Node(bus, str(parent[0]), str(parent[1])).role() == 'list')
    check('the Mods list holds the second mod too', find(window, ('list item',), 'Blueprints Expanded') is not None)
    check("a rich-text title reads as its visible text", find(window, ('list item',), 'Universal Electrolyzer Plus') is not None)
    if box is not None:
        before = 'checked' in box.states()
        mods = os.path.join(gs, 'mods', 'mods.json')

        def dlcs():
            try:
                return json.load(open(mods))['mods'][0]['enabledForDlc']
            except (OSError, ValueError, KeyError, IndexError):
                return None

        was = dlcs()
        box.act()

        def turned():
            return dlcs() != was

        # (While any OxygenNotIncluded process runs on the machine, another test's, the launcher
        # refuses the change and says so, as it does for a click: the press arrived.)
        def refused():
            return find(window, where=lambda n, r, nm, st: nm.startswith("Couldn't change it: The game is running"), timeout=0) is not None

        if wait(lambda: turned() or refused()) and not turned():
            print('note a game runs on this machine: the launcher refused the change (as for a click)')
        else:
            check('a check box acts through the API (mods.json)', turned())
            check('the check box reads its new state', wait(lambda: ('checked' in box.states()) != before))
    search = find(window, ENTRY, where=lambda n, r, nm, st: nm.startswith('Search '))
    check('the Mods search is a text field named by its placeholder', search is not None)
    if dump_path:
        dump(window, dump_path + '-mods.txt')

    # The Sandbox page: the site field takes a value and a caret, Add acts.
    find(window, TAB, 'Sandbox').act()
    site = find(window, ENTRY, 'example.com or https://example.com/files/', timeout=15)
    if check('the Sandbox site field reads', site is not None):
        check('it is an editable text', 'org.a11y.atspi.EditableText' in site.interfaces(), str(site.interfaces()))
        site.iface('org.a11y.atspi.EditableText').SetTextContents('a11y.example.net')
        text = site.iface('org.a11y.atspi.Text')
        check('the field takes a value through the API', wait(lambda: str(text.GetText(0, -1)) == 'a11y.example.net'))
        site.iface('org.a11y.atspi.Component').GrabFocus()
        check('the field takes the focus', wait(lambda: 'focused' in site.states()))
        check('its caret is at the end', wait(lambda: int(site.prop('org.a11y.atspi.Text', 'CaretOffset')) == len('a11y.example.net')))
        text.SetCaretOffset(4)
        check('the caret moves through the API', wait(lambda: int(site.prop('org.a11y.atspi.Text', 'CaretOffset')) == 4))
        check('a character reads at its offset', str(text.GetText(4, 6)) == 'a11y.example.net'[4:6], str(text.GetText(4, 6)))
        ext = text.GetCharacterExtents(4, dbus.UInt32(1))
        check('a character has a box in the window', int(ext[2]) > 0 and int(ext[3]) > 0, str(ext))
        add = find(window, BUTTON, 'Add')
        check('Add acts', add is not None and add.act())
        policy = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.dirname(gs)))), 'data', 'oni-moono', 'sandbox', 'policy.json')
        check('the typed website is allowed (policy.json)', wait(lambda: os.path.exists(policy) and 'a11y.example.net' in open(policy).read()), policy)
        levels = find(window, ('radio button',), 'Strict')
        check('the sandbox levels are radio buttons', levels is not None)
    if dump_path:
        dump(window, dump_path + '-sandbox.txt')

    # A tweaks page: its switches, named by their rows, act.
    sim = find(window, TAB, where=lambda n, r, nm, st: nm.startswith('Simulation'))
    if check('a tweaks section is a tab', sim is not None):
        sim.act()
        sw = find(window, SWITCH, timeout=15)
        if check('a tweak is a switch named by its row', sw is not None and sw.label() != ''):
            # (A switch is a toggle button: pressed when on.)
            before = bool({'checked', 'pressed'} & sw.states())
            sw.act()
            check('the switch acts through the API', wait(lambda: bool({'checked', 'pressed'} & sw.states()) != before))

    # Versions (a GitHub install, ONI_TEST_GITHUB_INSTALL): the Play page's link opens a modal
    # dialog whose versions are a list's items, named by the version and its tags, the one playing
    # selected; another chosen through the API; Close closes it.
    find(window, TAB, 'Play').act()
    versions = find(window, ('link',), 'Versions', timeout=15)
    if check('Versions is a link', versions is not None) and check('Versions acts', versions.act()):
        check('Versions is a dialog', find(window, ('dialog',), timeout=10) is not None)
        playing = find(window, ('list item',), timeout=10, where=lambda n, r, nm, st: nm.startswith('2026.12.05.01') and 'playing' in nm)
        check('a version reads as a list item named by its version and tags', playing is not None)
        check('the version playing is selected', playing is not None and 'selected' in playing.states())
        # (Installed by check-launcher.sh's runs before this one: "2026.12.20.01 · installed · latest".)
        latest = find(window, ('list item',), where=lambda n, r, nm, st: nm.startswith('2026.12.20.01') and 'latest' in nm)
        if check('the latest release is a list item', latest is not None):
            latest.act()
            check('its action chooses it', wait(lambda: 'selected' in latest.states()))
        use = find(window, BUTTON, 'Use this version')
        check('Use this version is a button, enabled for it', use is not None and 'sensitive' in use.states())
        if dump_path:
            dump(window, dump_path + '-versions.txt')
        close = find(window, BUTTON, 'Close')
        check('Close closes Versions', close is not None and close.act() and wait(lambda: find(window, ('dialog',), timeout=0) is None))

    # The Load picker: a modal dialog, its search field focused, the colonies a tree whose items
    # open to their saves; a save's action loads it (the run ends there). (AccessKit's AT-SPI
    # adapter has no expanded state yet: a colony's opening shows as its saves appearing.)
    find(window, TAB, 'Play').act()
    load = find(window, BUTTON, 'Load…', timeout=15)
    check('Load… acts', load is not None and load.act())
    dialog = find(window, ('dialog',), timeout=10)
    if check('the Load picker is a dialog', dialog is not None):
        check('the page under the dialog is not in the tree', find(window, BUTTON, 'Play', timeout=1) is None)
        search = find(window, ENTRY, 'Search colonies')
        check('its search field has the focus', search is not None and wait(lambda: 'focused' in search.states()))
        tree = find(window, ('tree', 'tree table'))
        check('the colonies are a tree', tree is not None)
        alpha = find(window, ('tree item',), 'Alpha Base')
        if check('a colony is a tree item', alpha is not None):
            check('it is closed (no saves under it)', len(alpha.children()) == 0)
            alpha.act()
            check('its action opens it: its saves are tree items inside it', wait(lambda: any(c.role() == 'tree item' for c in alpha.children())))
            if search is not None:
                search.iface('org.a11y.atspi.EditableText').SetTextContents('beta')
                check(
                    'the search filters the tree',
                    wait(
                        lambda: (
                            find(window, ('tree item',), 'Alpha Base', timeout=0) is None and find(window, ('tree item',), 'Beta Colony', timeout=0) is not None
                        )
                    ),
                )
                search.iface('org.a11y.atspi.EditableText').SetTextContents('')
                wait(lambda: find(window, ('tree item',), 'Alpha Base', timeout=0) is not None)
            if dump_path:
                dump(window, dump_path + '-load.txt')
            save = find(window, ('tree item',), timeout=10, where=lambda n, r, nm, st: nm.startswith('Autosave'))
            check('a save acts (loads it)', save is not None and save.act())
            # The load is handled on the launcher's next frame: wait for its log line before this
            # script ends and check-launcher.sh ends the launcher (a loaded machine lost the race).
            log = os.path.join(gs, 'oni-moono', 'launcher.log')
            wait(lambda: os.path.exists(log) and 'the game starts into' in open(log, encoding='utf-8', errors='replace').read(), timeout=20)
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
