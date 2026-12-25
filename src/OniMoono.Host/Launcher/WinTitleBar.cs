#nullable enable
using System;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    /// The launcher's title bar on Windows (docs/LAUNCHER.md, "Title bar"): SDL's window keeps its
    /// native frame (WS_OVERLAPPEDWINDOW: the shadow, Windows 11's round corners, the edges that
    /// resize it), and a subclass of its window procedure (comctl32's SetWindowSubclass, under
    /// AccessKit's, which is installed after it) gives the caption's height to the client area
    /// (WM_NCCALCSIZE) and says what each point of the drawn strip is (WM_NCHITTEST, TitleBar):
    /// the strip is the caption (drag, double click, Aero Snap, the system menu on a right click)
    /// and the drawn buttons are Windows' own caption buttons (HTMAXBUTTON: Windows 11's snap
    /// layouts on hover). Their hover and press come as non-client mouse messages, taken here
    /// (SDL sees no client mouse there) and drawn by LauncherWindow; a click is the system menu's
    /// command (WM_SYSCOMMAND). SDL's SDL_SetWindowHitTest can't answer HTMAXBUTTON, so it isn't
    /// used. Everything runs on the launcher's thread (SDL pumps the window's messages there).
    internal static unsafe class WinTitleBar
    {
        const uint WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84, WM_NCMOUSEMOVE = 0xA0, WM_NCLBUTTONDOWN = 0xA1, WM_NCLBUTTONUP = 0xA2,
            WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONDOWN = 0xA4, WM_NCRBUTTONUP = 0xA5, WM_NCMOUSELEAVE = 0x2A2, WM_MOUSEMOVE = 0x200,
            WM_SYSCOMMAND = 0x112, WM_DPICHANGED = 0x2E0, WM_NCDESTROY = 0x82, WM_ACTIVATE = 0x6,
            WM_SETTINGCHANGE = 0x1A, WM_SYSCOLORCHANGE = 0x15;
        const int SC_MINIMIZE = 0xF020, SC_MAXIMIZE = 0xF030, SC_CLOSE = 0xF060, SC_RESTORE = 0xF120, SC_KEYMENU = 0xF100;
        const int HTCLIENT = 1, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;
        const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
        const uint TME_LEAVE = 0x2, TME_NONCLIENT = 0x10, ABM_GETAUTOHIDEBAREX = 0xB, MONITOR_DEFAULTTONEAREST = 2;
        const nuint SubclassId = 0x4D6F6F6E; // "Moon"

        /// The window (0 until Install).
        public static nint Hwnd { get; private set; }
        /// Pixels a logical unit, as the last frame drew (the window's DPI over 96 before it).
        public static float Scale;
        /// What takes the pointer within the strip (logical units), as the last frame drew it.
        public static Box[] Widgets = [];
        /// The caption button under the pointer, and the one pressed on it (Client: none).
        public static TitleBar.Part Hover { get; private set; }
        public static TitleBar.Part Pressed { get; private set; }
        /// Called when Hover or Pressed change, or the system's colors or settings (a contrast
        /// theme): wakes the launcher's loop to draw them.
        public static Action? Changed;
        /// Explorer made the window's taskbar button (again, after Explorer restarted): the
        /// taskbar's progress can be set (TaskbarProgress).
        public static bool TaskbarButton { get; private set; }
        public static Action? TaskbarButtonCreated;
        static uint taskbarButtonCreated;
        static bool tracking;

        /// Subclasses SDL's window (before it shows, before AccessKit's subclass). False when the
        /// window has no HWND or the subclass failed: the native title bar stays.
        public static bool Install(nint hwnd)
        {
            if (hwnd == 0 || !OperatingSystem.IsWindows()) return false;
            fixed (char* name = "TaskbarButtonCreated") taskbarButtonCreated = RegisterWindowMessageW(name);
            if (SetWindowSubclass(hwnd, &Proc, SubclassId, 0) == 0) return false;
            Hwnd = hwnd;
            Scale = GetDpiForWindow(hwnd) / 96f;
            if (Scale <= 0) Scale = 1;
            // WM_NCCALCSIZE again: the caption's height goes to the client area.
            SetWindowPos(hwnd, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            return true;
        }

        /// Gives the window procedure back (after AccessKit gave its own back, before SDL's window goes).
        public static void Remove()
        {
            if (Hwnd == 0) return;
            RemoveWindowSubclass(Hwnd, &Proc, SubclassId);
            Hwnd = 0;
        }

        /// The client area's top left corner on the desktop.
        public static (int X, int Y)? Corner()
        {
            Point at = default;
            return Hwnd != 0 && ClientToScreen(Hwnd, &at) != 0 ? (at.X, at.Y) : null;
        }

        public static bool Maximized => Hwnd != 0 && IsZoomed(Hwnd) != 0;

        /// A caption button's command, as its click or the system menu gives it.
        public static void Command(TitleBar.Part part)
        {
            if (Hwnd == 0) return;
            int sc = part switch
            {
                TitleBar.Part.Minimize => SC_MINIMIZE,
                TitleBar.Part.Maximize => Maximized ? SC_RESTORE : SC_MAXIMIZE,
                TitleBar.Part.Close => SC_CLOSE,
                _ => 0,
            };
            if (sc != 0) PostMessageW(Hwnd, WM_SYSCOMMAND, sc, 0);
        }

        /// The top resize edge's height in pixels: the frame's, as the caption had it.
        static int ResizeEdge(nint hwnd)
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi == 0) dpi = 96;
            return GetSystemMetricsForDpi(SM_CYFRAME, dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
        }

        static void Set(TitleBar.Part hover, TitleBar.Part pressed)
        {
            if (hover == Hover && pressed == Pressed) return;
            (Hover, Pressed) = (hover, pressed);
            Changed?.Invoke();
        }

        [UnmanagedCallersOnly]
        static nint Proc(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data)
        {
            try
            {
                switch (msg)
                {
                    case WM_NCCALCSIZE when wp != 0:
                    {
                        // Windows' frame on the left, right and bottom; none at the top, where
                        // the caption was. Maximized, the window reaches past the screen by its
                        // frame: the client area starts at the work area's top.
                        var rect = (Rect*)lp;
                        int top = rect->Top;
                        var r = DefSubclassProc(hwnd, msg, wp, lp);
                        if (r != 0) return r;
                        rect->Top = top;
                        if (IsZoomed(hwnd) != 0)
                        {
                            rect->Top += ResizeEdge(hwnd);
                            AutoHideTaskbars(hwnd, rect);
                        }
                        return 0;
                    }
                    case WM_NCHITTEST:
                    {
                        // The frame's left, right and bottom edges are Windows'.
                        var def = DefSubclassProc(hwnd, msg, wp, lp);
                        if (def != HTCLIENT) return def;
                        var pt = new Point { X = (short)(lp & 0xFFFF), Y = (short)((lp >> 16) & 0xFFFF) };
                        ScreenToClient(hwnd, &pt);
                        Rect client;
                        GetClientRect(hwnd, &client);
                        var part = TitleBar.HitTest(pt.X, pt.Y, client.Right, Scale, IsZoomed(hwnd) != 0, ResizeEdge(hwnd), Widgets);
                        return TitleBar.WindowsCode(part);
                    }
                    case WM_NCMOUSEMOVE:
                    {
                        var part = TitleBar.ButtonOf(wp);
                        if (!tracking)
                        {
                            var t = new TrackMouse { Size = (uint)sizeof(TrackMouse), Flags = TME_LEAVE | TME_NONCLIENT, Window = hwnd };
                            tracking = TrackMouseEvent(&t) != 0;
                        }
                        // (A press let go outside the window: no longer held.)
                        Set(part, Pressed != TitleBar.Part.Client && (GetKeyState(0x01) & 0x8000) == 0 ? TitleBar.Part.Client : Pressed);
                        if (part != TitleBar.Part.Client) return 0;
                        break;
                    }
                    case WM_NCMOUSELEAVE:
                        tracking = false;
                        Set(TitleBar.Part.Client, TitleBar.Part.Client);
                        break;
                    case WM_MOUSEMOVE when Hover != TitleBar.Part.Client:
                        Set(TitleBar.Part.Client, Pressed);
                        break;
                    case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when TitleBar.ButtonOf(wp) is var down and not TitleBar.Part.Client:
                        Set(down, down);
                        return 0;
                    case WM_NCLBUTTONUP:
                    {
                        var up = TitleBar.ButtonOf(wp);
                        bool click = up != TitleBar.Part.Client && up == Pressed;
                        Set(up, TitleBar.Part.Client);
                        if (click) Command(up);
                        if (up != TitleBar.Part.Client) return 0;
                        break;
                    }
                    case WM_NCRBUTTONDOWN or WM_NCRBUTTONUP when TitleBar.ButtonOf(wp) is not TitleBar.Part.Client:
                        // (Windows' own would draw its classic buttons.)
                        return 0;
                    case WM_SYSCOMMAND when ((int)wp & 0xFFF0) == SC_KEYMENU && lp == ' ':
                        // Alt+Space: the system menu (SDL drops SC_KEYMENU, for Alt's menu bar).
                        return DefWindowProcW(hwnd, msg, wp, lp);
                    case WM_ACTIVATE or WM_SETTINGCHANGE or WM_SYSCOLORCHANGE:
                        Changed?.Invoke();
                        break;
                    case var created when created == taskbarButtonCreated && created != 0:
                        TaskbarButton = true;
                        TaskbarButtonCreated?.Invoke();
                        break;
                    case WM_DPICHANGED:
                    {
                        // SDL keeps the client area's size across a monitor of another DPI, but
                        // counts the caption the window no longer has: the client area would
                        // grow by it. Taken back here.
                        Rect before, after, window;
                        GetClientRect(hwnd, &before);
                        var r = DefSubclassProc(hwnd, msg, wp, lp);
                        GetClientRect(hwnd, &after);
                        int dw = after.Right - before.Right, dh = after.Bottom - before.Bottom;
                        if ((dw != 0 || dh != 0) && IsZoomed(hwnd) == 0 && GetWindowRect(hwnd, &window) != 0)
                            SetWindowPos(hwnd, 0, 0, 0, window.Right - window.Left - dw, window.Bottom - window.Top - dh, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
                        return r;
                    }
                    case WM_NCDESTROY:
                        RemoveWindowSubclass(hwnd, &Proc, SubclassId);
                        if (Hwnd == hwnd) Hwnd = 0;
                        break;
                }
            }
            catch (Exception)
            {
                // (Nothing may cross back into Windows.)
            }
            return DefSubclassProc(hwnd, msg, wp, lp);
        }

        /// Maximized over a taskbar that hides itself: two pixels of its edge left to the screen,
        /// or the taskbar could not be brought back with the pointer.
        static void AutoHideTaskbars(nint hwnd, Rect* rect)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var info = new MonitorInfo { Size = (uint)sizeof(MonitorInfo) };
            if (monitor == 0 || GetMonitorInfoW(monitor, &info) == 0) return;
            for (uint edge = 0; edge < 4; edge++)
            {
                var bar = new AppBarData { Size = (uint)sizeof(AppBarData), Edge = edge, Bounds = info.Monitor };
                if (SHAppBarMessage(ABM_GETAUTOHIDEBAREX, &bar) == 0) continue;
                switch (edge)
                {
                    case 0 when rect->Left <= info.Monitor.Left: rect->Left += 2; break;   // ABE_LEFT
                    case 1 when rect->Top <= info.Monitor.Top: rect->Top += 2; break;      // ABE_TOP
                    case 2 when rect->Right >= info.Monitor.Right: rect->Right -= 2; break; // ABE_RIGHT
                    case 3 when rect->Bottom >= info.Monitor.Bottom: rect->Bottom -= 2; break; // ABE_BOTTOM
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct TrackMouse { public uint Size, Flags; public nint Window; public uint HoverTime; }
        [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }
        [StructLayout(LayoutKind.Sequential)] struct AppBarData { public uint Size; public nint Window; public uint Message, Edge; public Rect Bounds; public nint Param; }

        [DllImport("comctl32.dll", ExactSpelling = true)]
        static extern int SetWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
        [DllImport("comctl32.dll", ExactSpelling = true)]
        static extern int RemoveWindowSubclass(nint hwnd, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id);
        [DllImport("comctl32.dll", ExactSpelling = true)]
        static extern nint DefSubclassProc(nint hwnd, uint msg, nint wp, nint lp);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern uint RegisterWindowMessageW(char* name);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern nint DefWindowProcW(nint hwnd, uint msg, nint wp, nint lp);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int PostMessageW(nint hwnd, uint msg, nint wp, nint lp);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int IsZoomed(nint hwnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern uint GetDpiForWindow(nint hwnd);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int ScreenToClient(nint hwnd, Point* point);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int ClientToScreen(nint hwnd, Point* point);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int GetClientRect(nint hwnd, Rect* rect);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int GetWindowRect(nint hwnd, Rect* rect);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int TrackMouseEvent(TrackMouse* track);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern short GetKeyState(int key);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern nint MonitorFromWindow(nint hwnd, uint flags);
        [DllImport("user32.dll", ExactSpelling = true)]
        static extern int GetMonitorInfoW(nint monitor, MonitorInfo* info);
        [DllImport("shell32.dll", ExactSpelling = true)]
        static extern nuint SHAppBarMessage(uint message, AppBarData* data);
    }
}
