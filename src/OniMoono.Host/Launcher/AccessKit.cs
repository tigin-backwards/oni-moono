#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// What a screen reader asked of a node (AccessKit's action request, copied off its thread).
    internal readonly record struct AxAction(byte Action, string Key, string? Value, int Anchor, int Caret, string? AnchorKey, string? CaretKey, double Y);

    /// The launcher's window seen by screen readers through AccessKit (accesskit-c,
    /// scripts/build-accesskit.sh, docs/LAUNCHER.md "Screen readers"): UI Automation on Windows
    /// (the subclassing adapter on SDL's HWND), AT-SPI on Linux (the unix adapter, on its own
    /// thread; nothing happens without a session bus or with accessibility off), NSAccessibility on
    /// macOS (the subclassing adapter on SDL's NSWindow). The library is loaded from the player's
    /// folder when the launcher opens; missing or failing, the launcher works as without it (one
    /// log line). AccessKit asks for the tree when an assistive client first queries the window
    /// (Active); until then no frame builds one (Ui.Ax is null). Each frame's tree is sent as
    /// the nodes that changed since the last one sent. Actions (a click, the focus, a field's
    /// text) arrive on any thread and wait in a queue for the window's next frame, which runs them
    /// through the widgets' own keyboard paths (Ui.RunAction); an SDL user event wakes it.
    internal sealed unsafe class AccessKitAdapter : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct Rect { public double X0, Y0, X1, Y1; }
        [StructLayout(LayoutKind.Sequential)] struct Affine { public double A, B, C, D, E, F; }
        [StructLayout(LayoutKind.Sequential)] struct TextPosition { public ulong Node; public nuint Index; }
        [StructLayout(LayoutKind.Sequential)] struct TextSelection { public TextPosition Anchor, Focus; }

        public const byte Click = 0, Focus = 1, Collapse = 3, Expand = 4, ReplaceSelectedText = 10, ScrollDown = 11, ScrollUp = 14,
            ScrollIntoView = 15, SetScrollOffset = 17, SetTextSelection = 18, SetValue = 20;

        static nint lib;
        static bool tried;
        static string? problem;
        static delegate* unmanaged<byte, nint> nodeNew;
        static delegate* unmanaged<nint, Rect, void> setBounds;
        static delegate* unmanaged<nint, Affine, void> setTransform;
        static delegate* unmanaged<nint, byte*, void> setLabel, setValue, setDescription;
        static delegate* unmanaged<nint, byte, void> addAction, setToggled, setLive;
        static delegate* unmanaged<nint, ulong, void> pushChild;
        static delegate* unmanaged<nint, byte, void> setSelected, setExpanded, setTextDirection;
        static delegate* unmanaged<nint, void> setDisabled, setModal, setClipsChildren, setReadOnly;
        static delegate* unmanaged<nint, nuint, void> setLevel, setSizeOfSet, setPositionInSet;
        static delegate* unmanaged<nint, double, void> setScrollY, setScrollYMin, setScrollYMax;
        static delegate* unmanaged<nint, TextSelection, void> setTextSelection;
        static delegate* unmanaged<nint, nuint, byte*, void> setCharacterLengths, setWordStarts;
        static delegate* unmanaged<nint, nuint, float*, void> setCharacterPositions, setCharacterWidths;
        static delegate* unmanaged<nuint, ulong, nint> updateNew;
        static delegate* unmanaged<nint, ulong, nint, void> updatePush;
        static delegate* unmanaged<nint, nint, void> updateSetTree;
        static delegate* unmanaged<ulong, nint> treeNew;
        static delegate* unmanaged<nint, byte*, void> treeSetToolkitName;
        static delegate* unmanaged<nint, void> requestFree;
        // Windows
        static delegate* unmanaged<nint, nint, nint, nint, nint, nint> winNew;
        static delegate* unmanaged<nint, void> winFree, winRaise;
        static delegate* unmanaged<nint, nint, nint, nint> winUpdate;
        // Linux
        static delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint> unixNew;
        static delegate* unmanaged<nint, void> unixFree;
        static delegate* unmanaged<nint, nint, nint, void> unixUpdate;
        static delegate* unmanaged<nint, byte, void> unixFocus;
        static delegate* unmanaged<nint, Rect, Rect, void> unixBounds;
        // macOS
        static delegate* unmanaged<nint, nint, nint, nint, nint, nint> macNew;
        static delegate* unmanaged<nint, void> macFree, macRaise;
        static delegate* unmanaged<nint, nint, nint, nint> macUpdate;
        static delegate* unmanaged<nint, byte, nint> macFocus;
        static delegate* unmanaged<byte*, void> macForwarder;

        static string LibraryName => OperatingSystem.IsWindows() ? "accesskit.dll" : OperatingSystem.IsMacOS() ? "libaccesskit.dylib" : "libaccesskit.so";

        static bool Load()
        {
            if (tried) return lib != 0;
            tried = true;
            var path = Path.Combine(AppContext.BaseDirectory, LibraryName);
            if (!File.Exists(path)) { problem = LibraryName + " is not in the player's folder"; return false; }
            try
            {
                lib = NativeLibrary.Load(path);
                nint F(string name) => NativeLibrary.GetExport(lib, "accesskit_" + name);
                nodeNew = (delegate* unmanaged<byte, nint>)F("node_new");
                setBounds = (delegate* unmanaged<nint, Rect, void>)F("node_set_bounds");
                setTransform = (delegate* unmanaged<nint, Affine, void>)F("node_set_transform");
                setLabel = (delegate* unmanaged<nint, byte*, void>)F("node_set_label");
                setValue = (delegate* unmanaged<nint, byte*, void>)F("node_set_value");
                setDescription = (delegate* unmanaged<nint, byte*, void>)F("node_set_description");
                addAction = (delegate* unmanaged<nint, byte, void>)F("node_add_action");
                setToggled = (delegate* unmanaged<nint, byte, void>)F("node_set_toggled");
                setLive = (delegate* unmanaged<nint, byte, void>)F("node_set_live");
                pushChild = (delegate* unmanaged<nint, ulong, void>)F("node_push_child");
                setSelected = (delegate* unmanaged<nint, byte, void>)F("node_set_selected");
                setExpanded = (delegate* unmanaged<nint, byte, void>)F("node_set_expanded");
                setTextDirection = (delegate* unmanaged<nint, byte, void>)F("node_set_text_direction");
                setDisabled = (delegate* unmanaged<nint, void>)F("node_set_disabled");
                setModal = (delegate* unmanaged<nint, void>)F("node_set_modal");
                setClipsChildren = (delegate* unmanaged<nint, void>)F("node_set_clips_children");
                setReadOnly = (delegate* unmanaged<nint, void>)F("node_set_read_only");
                setLevel = (delegate* unmanaged<nint, nuint, void>)F("node_set_level");
                setSizeOfSet = (delegate* unmanaged<nint, nuint, void>)F("node_set_size_of_set");
                setPositionInSet = (delegate* unmanaged<nint, nuint, void>)F("node_set_position_in_set");
                setScrollY = (delegate* unmanaged<nint, double, void>)F("node_set_scroll_y");
                setScrollYMin = (delegate* unmanaged<nint, double, void>)F("node_set_scroll_y_min");
                setScrollYMax = (delegate* unmanaged<nint, double, void>)F("node_set_scroll_y_max");
                setTextSelection = (delegate* unmanaged<nint, TextSelection, void>)F("node_set_text_selection");
                setCharacterLengths = (delegate* unmanaged<nint, nuint, byte*, void>)F("node_set_character_lengths");
                setWordStarts = (delegate* unmanaged<nint, nuint, byte*, void>)F("node_set_word_starts");
                setCharacterPositions = (delegate* unmanaged<nint, nuint, float*, void>)F("node_set_character_positions");
                setCharacterWidths = (delegate* unmanaged<nint, nuint, float*, void>)F("node_set_character_widths");
                updateNew = (delegate* unmanaged<nuint, ulong, nint>)F("tree_update_with_capacity_and_focus");
                updatePush = (delegate* unmanaged<nint, ulong, nint, void>)F("tree_update_push_node");
                updateSetTree = (delegate* unmanaged<nint, nint, void>)F("tree_update_set_tree_info");
                treeNew = (delegate* unmanaged<ulong, nint>)F("tree_info_new");
                treeSetToolkitName = (delegate* unmanaged<nint, byte*, void>)F("tree_info_set_toolkit_name");
                requestFree = (delegate* unmanaged<nint, void>)F("action_request_free");
                if (OperatingSystem.IsWindows())
                {
                    winNew = (delegate* unmanaged<nint, nint, nint, nint, nint, nint>)F("windows_subclassing_adapter_new");
                    winFree = (delegate* unmanaged<nint, void>)F("windows_subclassing_adapter_free");
                    winUpdate = (delegate* unmanaged<nint, nint, nint, nint>)F("windows_subclassing_adapter_update_if_active");
                    winRaise = (delegate* unmanaged<nint, void>)F("windows_queued_events_raise");
                }
                else if (OperatingSystem.IsMacOS())
                {
                    macNew = (delegate* unmanaged<nint, nint, nint, nint, nint, nint>)F("macos_subclassing_adapter_for_window");
                    macFree = (delegate* unmanaged<nint, void>)F("macos_subclassing_adapter_free");
                    macUpdate = (delegate* unmanaged<nint, nint, nint, nint>)F("macos_subclassing_adapter_update_if_active");
                    macFocus = (delegate* unmanaged<nint, byte, nint>)F("macos_subclassing_adapter_update_view_focus_state");
                    macRaise = (delegate* unmanaged<nint, void>)F("macos_queued_events_raise");
                    macForwarder = (delegate* unmanaged<byte*, void>)F("macos_add_focus_forwarder_to_window_class");
                }
                else
                {
                    unixNew = (delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)F("unix_adapter_new");
                    unixFree = (delegate* unmanaged<nint, void>)F("unix_adapter_free");
                    unixUpdate = (delegate* unmanaged<nint, nint, nint, void>)F("unix_adapter_update_if_active");
                    unixFocus = (delegate* unmanaged<nint, byte, void>)F("unix_adapter_update_window_focus_state");
                    unixBounds = (delegate* unmanaged<nint, Rect, Rect, void>)F("unix_adapter_set_root_window_bounds");
                }
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                problem = e.Message;
                lib = 0;
                return false;
            }
        }

        readonly nint adapter;
        readonly GCHandle self;
        readonly object gate = new();
        readonly ConcurrentQueue<AxAction> actions = new();
        readonly Action wake;
        readonly Action<string> log;
        readonly string title;
        volatile bool active;
        /// The last frame's tree (its root first) and focus, and what the client was last sent.
        List<AxNode>? frame;
        string frameFocus = "";
        float frameScale = 1;
        List<AxNode>? sent;
        Dictionary<string, int>? sentByKey;
        /// Node ids by key (the root's 0), and back.
        readonly Dictionary<string, ulong> ids = new() { [""] = 0 };
        readonly Dictionary<ulong, string> keys = new() { [0] = "" };
        ulong nextId = 1;

        /// An assistive client asked for the tree: frames build it (Ui.Ax).
        public bool Active => active;

        AccessKitAdapter(string title, Action wake, Action<string> log)
        {
            this.title = title;
            this.wake = wake;
            this.log = log;
            self = GCHandle.Alloc(this);
        }

        AccessKitAdapter(nint sdlWindow, string title, Action wake, Action<string> log) : this(title, wake, log)
        {
            var user = GCHandle.ToIntPtr(self);
            var activate = (nint)(delegate* unmanaged<nint, nint>)&OnActivate;
            var act = (nint)(delegate* unmanaged<nint, nint, void>)&OnAction;
            if (OperatingSystem.IsWindows())
            {
                // Before the window first shows (the adapter's condition).
                nint hwnd = Sdl.WindowPointer(sdlWindow, "SDL.window.win32.hwnd");
                if (hwnd != 0) adapter = winNew(hwnd, activate, user, act, user);
            }
            else if (OperatingSystem.IsMacOS())
            {
                nint nsWindow = Sdl.WindowPointer(sdlWindow, "SDL.window.cocoa.window");
                if (nsWindow != 0)
                {
                    // SDL keeps the keyboard focus on its window, not the view: the window class
                    // forwards accessibilityFocusedUIElement to it (once per process; the library
                    // stays loaded).
                    if (!forwarderAdded)
                    {
                        fixed (byte* name = "SDL3Window\0"u8) macForwarder(name);
                        forwarderAdded = true;
                    }
                    adapter = macNew(nsWindow, activate, user, act, user);
                }
            }
            else
            {
                var deactivate = (nint)(delegate* unmanaged<nint, void>)&OnDeactivate;
                adapter = unixNew(activate, user, act, user, deactivate, user);
            }
        }

        static bool forwarderAdded;

        /// The adapter for SDL's window `sdlWindow` (hidden still), or null when AccessKit is not
        /// there or ONI_LAUNCHER_A11Y=0 (logged once, as why).
        public static AccessKitAdapter? Create(nint sdlWindow, string title, Action wake, Action<string> log)
        {
            if (Environment.GetEnvironmentVariable("ONI_LAUNCHER_A11Y") == "0") return null;
            if (!Load())
            {
                log($"launcher: no screen-reader support ({problem})");
                return null;
            }
            var a = new AccessKitAdapter(sdlWindow, title, wake, log);
            if (a.adapter == 0)
            {
                log("launcher: no screen-reader support (the window has no native handle)");
                a.self.Free();
                return null;
            }
            return a;
        }

        /// The window's keyboard focus (macOS and Linux; the Windows adapter follows it itself).
        public void WindowFocus(bool focused)
        {
            if (OperatingSystem.IsMacOS()) { var e = macFocus(adapter, (byte)(focused ? 1 : 0)); if (e != 0) macRaise(e); }
            else if (!OperatingSystem.IsWindows()) unixFocus(adapter, (byte)(focused ? 1 : 0));
        }

        /// The window's place on the screen (AT-SPI's screen coordinates, X11's; Linux only).
        public void WindowBounds(int x, int y, int w, int h, int top, int left, int bottom, int right)
        {
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
            unixBounds(adapter, new Rect { X0 = x - left, Y0 = y - top, X1 = x + w + right, Y1 = y + h + bottom }, new Rect { X0 = x, Y0 = y, X1 = x + w, Y1 = y + h });
        }

        public bool TryAction(out AxAction a) => actions.TryDequeue(out a);

        /// After a frame that built the tree: it goes to the client (the nodes that changed).
        public void Publish(List<AxNode> nodes, string focus, float scale)
        {
            lock (gate) (frame, frameFocus, frameScale) = (nodes, focus, scale);
            var user = GCHandle.ToIntPtr(self);
            var factory = (nint)(delegate* unmanaged<nint, nint>)&OnUpdate;
            if (OperatingSystem.IsWindows()) { var e = winUpdate(adapter, factory, user); if (e != 0) winRaise(e); }
            else if (OperatingSystem.IsMacOS()) { var e = macUpdate(adapter, factory, user); if (e != 0) macRaise(e); }
            else unixUpdate(adapter, factory, user);
        }

        public void Dispose()
        {
            if (adapter != 0)
            {
                if (OperatingSystem.IsWindows()) winFree(adapter);
                else if (OperatingSystem.IsMacOS()) macFree(adapter);
                else unixFree(adapter);
            }
            if (self.IsAllocated) self.Free();
        }

        static AccessKitAdapter? From(nint user) => user == 0 ? null : GCHandle.FromIntPtr(user).Target as AccessKitAdapter;

        [UnmanagedCallersOnly]
        static nint OnActivate(nint user)
        {
            var a = From(user);
            if (a == null) return 0;
            lock (a.gate)
            {
                try
                {
                    // The last frame's tree when there is one; else the window alone, until the
                    // next frame (woken here) builds it.
                    var nodes = a.frame ?? A11yTree.Empty(a.title);
                    var update = a.Build(nodes, a.frame != null ? a.frameFocus : "", a.frameScale, full: true);
                    a.active = true;
                    a.wake();
                    return update;
                }
                catch (Exception e)
                {
                    // (Never back into AccessKit with nothing: the window alone.)
                    a.Problem(e);
                    a.sent = null;
                    return a.Build(A11yTree.Empty(a.title), "", 1, full: true);
                }
            }
        }

        /// A failure in a callback: logged once; the tree goes again whole next time.
        void Problem(Exception e)
        {
            if (failed) return;
            failed = true;
            log($"launcher: screen-reader tree failed: {e.GetType().Name}: {e.Message}");
        }

        bool failed;

        [UnmanagedCallersOnly]
        static nint OnUpdate(nint user)
        {
            var a = From(user);
            if (a == null) return 0;
            lock (a.gate)
            {
                try { return a.Build(a.frame ?? A11yTree.Empty(a.title), a.frameFocus, a.frameScale, full: a.sent == null); }
                catch (Exception e)
                {
                    a.Problem(e);
                    // The tree as the client has it, its focus on the window.
                    a.frameFocus = "";
                    return updateNew(0, 0);
                }
            }
        }

        [UnmanagedCallersOnly]
        static void OnDeactivate(nint user)
        {
            var a = From(user);
            if (a == null) return;
            lock (a.gate)
            {
                a.active = false;
                a.sent = null;
                a.sentByKey = null;
            }
        }

        [UnmanagedCallersOnly]
        static void OnAction(nint request, nint user)
        {
            var a = From(user);
            if (request == 0) return;
            try
            {
                if (a == null) return;
                byte* r = (byte*)request;
                byte action = r[0];
                ulong node = *(ulong*)(r + 24);
                bool hasData = r[32] != 0;
                int tag = *(int*)(r + 40);
                string? value = null;
                int anchor = -1, caret = -1;
                string? anchorKey = null, caretKey = null;
                double y = 0;
                if (hasData && tag == 1) value = Marshal.PtrToStringUTF8(*(nint*)(r + 48));
                lock (a.gate)
                {
                    if (!a.keys.TryGetValue(node, out var key)) return;
                    if (hasData && tag == 7)
                    {
                        a.keys.TryGetValue(*(ulong*)(r + 48), out anchorKey);
                        anchor = (int)*(nuint*)(r + 56);
                        a.keys.TryGetValue(*(ulong*)(r + 64), out caretKey);
                        caret = (int)*(nuint*)(r + 72);
                    }
                    else if (hasData && tag == 6) y = *(double*)(r + 56);
                    a.actions.Enqueue(new AxAction(action, key, value, anchor, caret, anchorKey, caretKey, y));
                }
                a.wake();
            }
            finally
            {
                requestFree(request);
            }
        }

        ulong Id(string key)
        {
            if (ids.TryGetValue(key, out var id)) return id;
            id = nextId++;
            ids[key] = id;
            keys[id] = key;
            return id;
        }

        /// A tree update: every node (full), or those not the same as last sent; then they are what
        /// the client has. Under the gate.
        nint Build(List<AxNode> nodes, string focus, float scale, bool full)
        {
            nint update = updateNew((nuint)(full ? nodes.Count : 8), Id(focus));
            if (full || sent == null)
            {
                nint tree = treeNew(0);
                fixed (byte* name = "Moono\0"u8) treeSetToolkitName(tree, name);
                updateSetTree(update, tree);
            }
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (!full && sent != null && sentByKey!.TryGetValue(n.Key, out var s) && n.Same(sent[s], nodes, sent) && (i != 0 || scale == sentScale)) continue;
                updatePush(update, Id(n.Key), Native(n, nodes, scale));
            }
            sent = nodes;
            sentScale = scale;
            sentByKey = new Dictionary<string, int>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++) sentByKey[nodes[i].Key] = i;
            return update;
        }

        float sentScale;

        nint Native(AxNode n, List<AxNode> nodes, float scale)
        {
            nint p = nodeNew((byte)n.Role);
            setBounds(p, new Rect { X0 = n.Bounds.X, Y0 = n.Bounds.Y, X1 = n.Bounds.Right, Y1 = n.Bounds.Bottom });
            // The tree's units are the window's logical ones; AccessKit's are its pixels.
            if (n.Role == AxRole.Window) setTransform(p, new Affine { A = scale, D = scale });
            Str(p, setLabel, n.Label);
            Str(p, setValue, n.Value);
            Str(p, setDescription, n.Description);
            foreach (var c in n.Children) pushChild(p, Id(nodes[c].Key));
            if (n.Disabled) setDisabled(p);
            if (n.Focusable && !n.Disabled) addAction(p, Focus);
            if (n.Clickable && !n.Disabled) addAction(p, Click);
            if (n.Toggled >= 0) setToggled(p, (byte)n.Toggled);
            if (n.Selected >= 0) setSelected(p, (byte)n.Selected);
            if (n.Expanded >= 0)
            {
                setExpanded(p, (byte)n.Expanded);
                if (!n.Disabled) addAction(p, n.Expanded == 1 ? Collapse : Expand);
            }
            if (n.Modal) setModal(p);
            if (n.Level > 0) setLevel(p, (nuint)n.Level);
            if (n.Size > 0) { setSizeOfSet(p, (nuint)n.Size); setPositionInSet(p, (nuint)Math.Max(1, n.Pos)); }
            if (n.InScroll) addAction(p, ScrollIntoView);
            if (n.Role == AxRole.Status) setLive(p, 1);
            if (n.Role == AxRole.ScrollView)
            {
                setClipsChildren(p);
                if (n.ScrollMax > 0)
                {
                    setScrollY(p, n.ScrollY);
                    setScrollYMin(p, 0);
                    setScrollYMax(p, n.ScrollMax);
                    addAction(p, ScrollDown);
                    addAction(p, ScrollUp);
                    addAction(p, SetScrollOffset);
                }
            }
            if (n.Role == AxRole.TextInput)
            {
                addAction(p, SetValue);
                addAction(p, ReplaceSelectedText);
                addAction(p, SetTextSelection);
                if (n.Caret >= 0)
                {
                    ulong run = Id(n.Key + "#run");
                    setTextSelection(p, new TextSelection { Anchor = new TextPosition { Node = run, Index = (nuint)n.Anchor }, Focus = new TextPosition { Node = run, Index = (nuint)n.Caret } });
                }
            }
            if (n.Role == AxRole.Label) setReadOnly(p);
            if (n.CharLengths != null)
            {
                // (Left to right: without a direction AccessKit gives the characters no boxes.)
                setTextDirection(p, 0);
                fixed (byte* l = n.CharLengths) setCharacterLengths(p, (nuint)n.CharLengths.Length, l);
                fixed (float* x = n.CharPositions) setCharacterPositions(p, (nuint)n.CharPositions!.Length, x);
                fixed (float* w = n.CharWidths) setCharacterWidths(p, (nuint)n.CharWidths!.Length, w);
                fixed (byte* s = n.WordStarts) setWordStarts(p, (nuint)n.WordStarts!.Length, s);
            }
            return p;
        }

        static void Str(nint node, delegate* unmanaged<nint, byte*, void> set, string? s)
        {
            if (s == null) return;
            int n = Encoding.UTF8.GetByteCount(s);
            Span<byte> buf = n < 512 ? stackalloc byte[n + 1] : new byte[n + 1];
            Encoding.UTF8.GetBytes(s, buf);
            buf[n] = 0;
            // (AccessKit copies the string; an embedded NUL would cut it, which is harmless.)
            fixed (byte* p = buf) set(node, p);
        }
    }
}
