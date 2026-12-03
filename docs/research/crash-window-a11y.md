# The crash window's accessibility on Linux (AT-SPI)

The Linux crash window (`crash_window_linux.c`) draws every control itself into an SDL 3 window
surface, so assistive technology (Orca, accerciser, Dogtail tests) saw nothing in it: no
buttons, no text, no focus. Windows' window uses real Win32 controls and is accessible already;
macOS has NSAccessibility elements (`crash_a11y_mac.c`, landed the same day). This page is how Linux got
AT-SPI, and why that way. Measured 2026-12-02.

## What a fix must meet

- A post-crash process: the window is a fresh image (`OniMoono --crash-window FD`) that loads as
  little as it can, as the driver or a library may be what crashed.
- No hard dependency: with no accessibility bus, no D-Bus library or a broken one, the window
  shows and works exactly as before. It must never wait on the bus before it shows.
- Desktops, Flatpak (Steam's Flatpak), the Steam Runtime and snaps: the bus found the ways
  toolkits find it.
- Small, little to maintain, no new build tool.

## Options

### SDL 3 itself

None. SDL 3 (BRUTAL's build beside the player) exports no accessibility API
(`nm -D libSDL3.so.0`: nothing named access or a11y) and has no hint for it. AccessKit's
maintainers keep an SDL 3 example of their own (below), which is the integration SDL points to.

### (a) AccessKit (`accesskit_c`)

- License: MIT or Apache-2.0 (plus a Chromium BSD notice for parts). Compatible.
- Release 0.23.2 (2026-11-01) ships prebuilt static and shared libraries for Linux (x86, x86_64),
  macOS (arm64, x86_64), Windows, iOS and Android in one 68 MB zip. Building from source needs
  Rust (160 crates in its lock file; the Unix adapter pulls zbus and the async-io/executor
  stack).
- Size: `libaccesskit.so` for Linux x86_64 is 23.7 MB, 2.0 MB stripped; it needs only libc and
  libgcc_s (zbus is pure Rust: no libdbus). The macOS dylib is 0.84 MB (arm64).
- Integration: an adapter per platform. On Unix `accesskit_unix_adapter_new` runs its own
  threads and async executor; the app pushes tree updates (`update_if_active`) and gets action
  requests on the adapter's thread, to post to its own loop. It reads `AT_SPI_BUS_ADDRESS`,
  `org.a11y.Bus` and `org.a11y.Status.IsEnabled` (strings in the library), so it stays idle
  until assistive technology is on.
- Maturity: the Unix adapter is used by egui, Slint and others, and works with Orca. Text
  needs AccessKit's text-run model (each run's character lengths, positions and widths) for
  the caret and offsets.
- Both platforms: yes. Its SDL example (`examples/sdl/hello_world.c`) builds one adapter for an
  SDL 3 window on Unix, macOS (`accesskit_macos_subclassing_adapter_for_window` with the
  window's `SDL_PROP_WINDOW_COCOA_WINDOW_POINTER`, plus a focus forwarder on the `SDL3Window`
  class), Windows and iOS. One tree would serve Linux and macOS cleanly.

Against it here: a prebuilt Rust binary from a GitHub release (or Rust in the build, which has
no Rust today) to vendor, record and update for two platforms; 2 MB on Linux for a window of
about fifteen elements; a thread pool and an async runtime started in a post-crash process.

### (b) A small AT-SPI server of our own over libdbus (by `dlopen`)

- `libdbus-1.so.3` is on every Linux desktop, in the Flatpak runtimes and in the Steam Runtime
  (scout, soldier, sniper); loaded only when the bus is there, as the window loads libcurl and
  fontconfig. No new third-party code, nothing to ship.
- The protocol is small for a static window: register on the accessibility bus
  (`org.a11y.Bus.GetAddress`, then `org.a11y.atspi.Socket.Embed` on the registry), then answer
  `Accessible`, `Component`, `Action`, `Text`, `EditableText`, `Application` and
  `org.freedesktop.DBus.Properties`, and send `org.a11y.atspi.Event.Object` signals
  (`StateChanged`, `TextChanged`, `ChildrenChanged`). Qt does exactly this (QtDBus, no ATK).
- Our loop stays ours: one thread waits on the bus's socket and wakes the SDL loop with an
  event; every D-Bus call is answered on the window's thread, where the window's state lives.
- About 1,300 lines of C, no build changes.

### (c) ATK and atk-bridge (GLib) by `dlopen`

- Loads GLib, GObject, ATK, atk-bridge, libatspi and libdbus into the post-crash process, and
  needs GLib's main context iterated from our loop.
- The objects would be GObject subclasses registered by function pointers through `dlopen`:
  much glue, fragile across GLib versions. GTK 4 itself dropped ATK for its own AT-SPI code.

## Decision

**(b), our own AT-SPI over libdbus.** It loads one system library that every target has, only
when assistive technology is on; it adds no third-party code or binary; it keeps the window's
single thread as the only place its state is touched; and the elements come from the same
platform-neutral description the macOS work uses (`crash_a11y.h`: role, name, value, state,
frame, press, focus, set value), so the two platforms share the model and differ only in the
adapter.

AccessKit would serve Linux and macOS from one tree (evidence above), at the cost of a 2 MB
(Linux) and 0.8 MB (macOS) prebuilt Rust library per architecture and its runtime threads. As
the macOS adapter is written already and both now share one description, switching would save
little. It stays the choice if the crash window ever grows real widgets (lists, menus) or
another drawn UI needs accessibility.

## How it works (`crash_a11y_linux.c`)

- **When.** After the window shows, a thread looks for the bus: `AT_SPI_BUS_ADDRESS` (Flatpak
  sets it), else the session bus's `org.a11y.Bus` (the session bus only from
  `DBUS_SESSION_BUS_ADDRESS` or `$XDG_RUNTIME_DIR/bus`: never autolaunched). It registers only
  while `org.a11y.Status` says `IsEnabled` or `ScreenReaderEnabled` (as Qt and AccessKit do),
  and watches for it to turn on. `NO_AT_BRIDGE=1` or `ONI_MOONO_CRASH_A11Y=off` turn it off.
  Every call has a time bound; any failure leaves the window as it was.
- **Tree.** The application (`/org/a11y/atspi/accessible/root`), one frame (the window, named
  as its title), and the parts shown: the headline, error line, details and the upload line as
  labels with text; Show details, Close, Report on GitHub, Send without a GitHub account, the
  zip, Show in folder and Copy path as push buttons with one action, `click`; the dump's check
  box (`checked`); the note as a multi-line editable text with the placeholder as its name.
- **States.** `enabled` and `sensitive` follow whether the part takes a click now (Report while
  uploading, Send once sent); `focusable` and `focused` follow the window's own Tab focus;
  `showing`, `visible`, `active` on the frame while it has the keyboard.
- **Actions.** `click` (and `GrabFocus`) go through the window's own paths: the part focused,
  then `activate(part)`, as a click does. The note takes `SetTextContents`, `InsertText` and
  `DeleteText`.
- **Events.** After each redraw the parts are compared with the last ones sent:
  `object:state-changed:focused`, `:checked`, `:enabled`/`:sensitive`, `object:children-changed`
  when a part shows or hides, `object:text-changed:insert`/`:delete` and
  `object:text-caret-moved` for the note.
- **Extents** in screen coordinates (the window's position from SDL plus the part's frame), in
  window coordinates for `coord_type` 1. On Wayland a window has no screen position, as for any
  toolkit there.

## Checked

`scripts/check-native-crash.sh` (Linux live part, under Xvfb): a session bus
(`dbus-run-session`), `at-spi-bus-launcher` and `at-spi2-registryd`, `IsEnabled` set; a crash
with the window on; then a client through libatspi itself (the library Orca uses, by `ctypes`)
reads the tree, presses Show details and Close, toggles the check box and reads and sets the
note. Skipped where at-spi2-core is not installed.
