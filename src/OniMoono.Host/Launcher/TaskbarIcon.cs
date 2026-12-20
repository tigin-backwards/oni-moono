#nullable enable
using System;
using System.Runtime.InteropServices;
using ObjC = OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Host.Launcher
{
    /// TaskbarProgress shown (docs/LAUNCHER.md, "Progress on the taskbar"): on Windows the
    /// window's taskbar button (ITaskbarList3, made on the window's thread once Explorer made the
    /// button, WinTitleBar.TaskbarButton), on macOS the Dock icon (NSApp.dockTile: the app's
    /// icon with a progress bar over it). Linux shows none. A state is sent only when it
    /// changes; anything missing (no COM, no Dock) leaves it out with one log line.
    internal sealed unsafe class TaskbarIcon : IDisposable
    {
        readonly nint hwnd;
        readonly bool waitForButton;
        readonly Action<string> log;
        (TaskbarProgress.State State, int Permille) shown;
        bool off, dirty, told;

        /// `hwnd`: the launcher's window on Windows; `waitForButton`: its taskbar button's message
        /// comes through WinTitleBar's subclass.
        public TaskbarIcon(nint hwnd, bool waitForButton, Action<string> log)
        {
            this.hwnd = hwnd;
            this.waitForButton = waitForButton;
            this.log = log;
            if (OperatingSystem.IsWindows()) WinTitleBar.TaskbarButtonCreated = () => dirty = true;
            else if (!OperatingSystem.IsMacOS()) off = true;
        }

        public void Show(TaskbarProgress.State state, double fraction)
        {
            if (off) return;
            var next = (state, state == TaskbarProgress.State.Normal ? (int)Math.Round(Math.Clamp(fraction, 0, 1) * 1000) : 0);
            if (next == shown && !dirty) return;
            if (OperatingSystem.IsWindows() && waitForButton && !WinTitleBar.TaskbarButton) return;
            try
            {
                if (OperatingSystem.IsWindows()) Windows(next.Item1, next.Item2);
                else Mac(next.Item1, next.Item2);
                if (!told && next.Item1 != TaskbarProgress.State.None)
                {
                    told = true;
                    log($"launcher: progress on the {(OperatingSystem.IsMacOS() ? "Dock icon" : "taskbar")} ({next.Item1})");
                }
                shown = next;
                dirty = false;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException)
            {
                Off(e.Message);
            }
        }

        void Off(string why)
        {
            off = true;
            log($"launcher: no progress on the {(OperatingSystem.IsMacOS() ? "Dock icon" : "taskbar")} ({why})");
        }

        public void Dispose()
        {
            if (!off && shown.State != TaskbarProgress.State.None) Show(TaskbarProgress.State.None, 0);
            if (OperatingSystem.IsWindows()) WinTitleBar.TaskbarButtonCreated = null;
            if (list != 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(list, 2))(list); // Release
                list = 0;
            }
            if (comInitialized) CoUninitialize();
            comInitialized = false;
            if (dockView != 0) ObjC.Release(ref dockView);
        }

        // ----- Windows: ITaskbarList3 -----

        nint list;
        bool comInitialized;

        static nint Vtbl(nint obj, int slot) => (*(nint**)obj)[slot];

        void Windows(TaskbarProgress.State state, int permille)
        {
            if (list == 0)
            {
                int hr = CoInitializeEx(0, 2); // COINIT_APARTMENTTHREADED
                if (hr >= 0) comInitialized = true; // S_OK, S_FALSE (an Uninitialize owed either way)
                else if (hr != unchecked((int)0x80010106)) throw new COMException("CoInitializeEx", hr); // RPC_E_CHANGED_MODE: COM is there
                Guid clsid = new("56FDF344-FD6D-11d0-958A-006097C9A090"), iid = new("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF");
                nint obj;
                hr = CoCreateInstance(&clsid, 0, 1, &iid, &obj); // CLSCTX_INPROC_SERVER
                if (hr < 0 || obj == 0) throw new COMException("CoCreateInstance(TaskbarList)", hr);
                list = obj;
                hr = ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(list, 3))(list); // HrInit
                if (hr < 0) throw new COMException("HrInit", hr);
            }
            // ITaskbarList3: SetProgressValue (9), SetProgressState (10).
            var setValue = (delegate* unmanaged[Stdcall]<nint, nint, ulong, ulong, int>)Vtbl(list, 9);
            var setState = (delegate* unmanaged[Stdcall]<nint, nint, int, int>)Vtbl(list, 10);
            int flag = state switch
            {
                TaskbarProgress.State.Indeterminate => 1, // TBPF_INDETERMINATE
                TaskbarProgress.State.Normal => 2,        // TBPF_NORMAL
                TaskbarProgress.State.Error => 4,         // TBPF_ERROR
                _ => 0,                                   // TBPF_NOPROGRESS
            };
            if (state == TaskbarProgress.State.Error) setValue(list, hwnd, 1000, 1000);
            else if (state == TaskbarProgress.State.Normal) setValue(list, hwnd, (ulong)permille, 1000);
            int r = setState(list, hwnd, flag);
            if (r < 0) throw new COMException("SetProgressState", r);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        static extern int CoInitializeEx(nint reserved, uint flags);
        [DllImport("ole32.dll", ExactSpelling = true)]
        static extern void CoUninitialize();
        [DllImport("ole32.dll", ExactSpelling = true)]
        static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* obj);

        // ----- macOS: the Dock tile -----

        nint dockView, dockBar;

        [StructLayout(LayoutKind.Sequential)] struct CGRect { public double X, Y, W, H; }
        [StructLayout(LayoutKind.Sequential)] struct CGSize { public double W, H; }

        void Mac(TaskbarProgress.State state, int permille)
        {
            using var pool = ObjC.Pool();
            var app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));
            var tile = app != 0 ? ObjC.Send(app, ObjC.Sel("dockTile")) : 0;
            if (tile == 0) throw new InvalidOperationException("no Dock tile");
            // (The Dock has no error look: the progress just goes.)
            if (state is TaskbarProgress.State.None or TaskbarProgress.State.Error)
            {
                if (dockView == 0) return;
                ObjC.Call(tile, ObjC.Sel("setContentView:"), 0);
                ObjC.Call(tile, ObjC.Sel("display"));
                ObjC.Release(ref dockView);
                dockBar = 0;
                return;
            }
            if (dockView == 0)
            {
                // The app's icon, the tile's size, with a bar along its lower part.
                var size = ((delegate* unmanaged<nint, nint, CGSize>)ObjC.MsgSend)(tile, ObjC.Sel("size"));
                var initWithFrame = (delegate* unmanaged<nint, nint, CGRect, nint>)ObjC.MsgSend;
                var view = initWithFrame(ObjC.Send(ObjC.Class("NSImageView"), ObjC.Sel("alloc")), ObjC.Sel("initWithFrame:"), new CGRect { W = size.W, H = size.H });
                if (view == 0) throw new InvalidOperationException("no NSImageView");
                ObjC.Call(view, ObjC.Sel("setImage:"), ObjC.Send(app, ObjC.Sel("applicationIconImage")));
                ObjC.Call(view, ObjC.Sel("setImageScaling:"), 3); // NSImageScaleProportionallyUpOrDown
                var bar = initWithFrame(ObjC.Send(ObjC.Class("NSProgressIndicator"), ObjC.Sel("alloc")), ObjC.Sel("initWithFrame:"),
                    new CGRect { X = size.W * 0.1, Y = size.H * 0.06, W = size.W * 0.8, H = Math.Max(12, size.H * 0.12) });
                if (bar == 0) { ObjC.Release(ref view); throw new InvalidOperationException("no NSProgressIndicator"); }
                ObjC.Call(bar, ObjC.Sel("setStyle:"), 0); // NSProgressIndicatorStyleBar
                ObjC.CallDouble(bar, ObjC.Sel("setMinValue:"), 0);
                ObjC.CallDouble(bar, ObjC.Sel("setMaxValue:"), 1);
                ObjC.Call(view, ObjC.Sel("addSubview:"), bar);
                dockBar = bar;
                ObjC.Release(ref bar); // (the view holds it)
                dockView = view;
                ObjC.Call(tile, ObjC.Sel("setContentView:"), dockView);
            }
            if (dockBar != 0)
            {
                ObjC.CallBool(dockBar, ObjC.Sel("setIndeterminate:"), state == TaskbarProgress.State.Indeterminate);
                ObjC.CallDouble(dockBar, ObjC.Sel("setDoubleValue:"), permille / 1000.0);
            }
            ObjC.Call(tile, ObjC.Sel("display"));
        }
    }
}
