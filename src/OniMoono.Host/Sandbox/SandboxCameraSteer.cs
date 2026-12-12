#nullable enable
using System;
using System.Collections.Generic;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's launcher moves the view on a pan key or a wheel turn itself, from the moment
    /// its window gets the event, while the game may be stopped by a collection
    /// (docs/tweaks/smooth-camera.md, "In the sandbox"). The key still goes to the game; each frame
    /// says which of the launcher's events it took (Frame.InputSequence), and the launcher applies
    /// the later ones to the frame's trajectory by ONI's camera rule (CameraTrajectory) from each
    /// event's time, so the next frame lands where the launcher is.
    ///
    /// What a key does follows the game's input: its bindings (the keyboard controller's, sent
    /// when they change), KInputController's modifiers (the key down fires only with exactly the
    /// binding's modifiers held; the key up always) and CameraController.OnKeyDown's order (zoom
    /// before the pans). Whether keys and the wheel move the camera at all (a text field has the
    /// focus, a dialog is open, the pointer is over a panel that takes the wheel) the frame says
    /// (Frame.CameraKeys); a key the game gives to something else after all moves the view until
    /// the next frame, which corrects it.
    internal sealed class SandboxCameraSteer
    {
        /// The most bindings the game may send.
        public const int MostBindings = 64;

        // ONI's camera actions as the game sends them (AsyncCameraView.CameraBindings).
        public const int PanUp = 0, PanDown = 1, PanLeft = 2, PanRight = 3, ZoomIn = 4, ZoomOut = 5;
        // KKeyCode's wheel "keys".
        public const int ScrollDown = 1001, ScrollUp = 1002;
        // ONI's Modifier flags and the keys behind them (KInputController.UpdateModifiers).
        const int Alt = 1, Ctrl = 2, Shift = 4, CapsLock = 8, Backtick = 16;
        const int LeftAlt = 308, RightAlt = 307, LeftControl = 306, RightControl = 305, LeftShift = 304, RightShift = 303, CapsLockKey = 301, BackQuote = 96;

        readonly record struct Binding(int Action, int Key, int Modifier);

        struct Event
        {
            public ushort Number;
            public double Time;
            public int DriveX, DriveY;  // the held pans after it (keys)
            public bool Pans;           // it changed them
            public int Zoom;            // +1 a turn up (ZoomIn), -1 down, 0 none
            public float U, V;          // the pointer, 0..1 from the left and the bottom (NaN: unknown)
        }

        readonly object gate = new();
        Binding[] bindings = [];
        float zoomFactor, minSize, maxSize, zoomSpeed;
        readonly HashSet<int> held = new();
        readonly HashSet<(int Key, int Modifier)> down = new();
        int left, right, up, downKey;
        ushort number;
        readonly List<Event> events = new();
        float pointerU = float.NaN, pointerV = float.NaN;

        /// Changes since the last Steer (SandboxPresentServer steers again after a handover).
        public int Version { get; private set; }

        /// The game's bindings and zoom limits (op 13): count, then the count's (action, key,
        /// modifier) triples, then zoomFactor, the smallest and largest size and zoomSpeed as
        /// float bits. Null when taken, else what was wrong (nothing changes then).
        public string? SetBindings(ReadOnlySpan<int> data)
        {
            if (data.Length < 1 || data[0] is < 0 or > MostBindings || data.Length != 1 + 3 * data[0] + 4) return "a binding list out of range";
            var list = new Binding[data[0]];
            for (int i = 0; i < list.Length; i++)
            {
                int action = data[1 + 3 * i], key = data[2 + 3 * i], modifier = data[3 + 3 * i];
                if (action is < PanUp or > ZoomOut || key is < 0 or > ScrollUp || modifier is < 0 or > 31) return "a binding out of range";
                list[i] = new(action, key, modifier);
            }
            int z = 1 + 3 * list.Length;
            float factor = BitConverter.Int32BitsToSingle(data[z]), min = BitConverter.Int32BitsToSingle(data[z + 1]),
                max = BitConverter.Int32BitsToSingle(data[z + 2]), speed = BitConverter.Int32BitsToSingle(data[z + 3]);
            if (!(factor >= 1 && factor <= 100) || !(min > 0 && min <= max && max < 1e6f) || !(speed >= 0 && speed < 1e6f)) return "zoom limits out of range";
            lock (gate)
            {
                bindings = list;
                (zoomFactor, minSize, maxSize, zoomSpeed) = (factor, min, max, speed);
                // As RebindControls: the keys down are let go.
                down.Clear();
                left = right = up = downKey = 0;
                Version++;
            }
            return null;
        }

        /// A new game (the display thread started): its frames count events from here on.
        public void Reset()
        {
            lock (gate)
            {
                events.Clear();
                Version++;
            }
        }

        /// The pointer in the window (0..1 from the left and the top), for a turn's zoom anchor.
        public void Pointer(double u, double v)
        {
            lock (gate) (pointerU, pointerV) = ((float)u, (float)(1 - v));
        }

        /// A key event the launcher forwards (`key`: Unity's KeyCode; `action`: GLFW's, 0 up, 1
        /// down, 2 repeat), numbered for the game. True: it changed what the view does.
        public bool Key(int key, int action, double time, out ushort numbered)
        {
            lock (gate)
            {
                numbered = ++number;
                if (action == 2) return false;
                bool press = action == 1;
                if (press) held.Add(key); else held.Remove(key);
                var e = new Event { Number = numbered, Time = time, U = pointerU, V = pointerV };
                int before = Drive();
                if (press)
                {
                    int mods = Modifiers();
                    if (!down.Add((key, mods))) return false;
                    int actions = Actions(key, mods);
                    // CameraController.OnKeyDown: the zooms, then the pans, the first one taken.
                    if ((actions & (1 << ZoomIn)) != 0) e.Zoom = 1;
                    else if ((actions & (1 << ZoomOut)) != 0) e.Zoom = -1;
                    else if ((actions & (1 << PanLeft)) != 0) left = 1;
                    else if ((actions & (1 << PanRight)) != 0) right = 1;
                    else if ((actions & (1 << PanUp)) != 0) up = 1;
                    else if ((actions & (1 << PanDown)) != 0) downKey = 1;
                }
                else
                {
                    // KInputController: every key definition of the key that is down goes up.
                    int actions = 0;
                    foreach (var d in down) if (d.Key == key) actions |= Actions(key, d.Modifier);
                    down.RemoveWhere(d => d.Key == key);
                    // CameraController.OnKeyUp: the first pan taken.
                    if ((actions & (1 << PanLeft)) != 0) left = 0;
                    else if ((actions & (1 << PanRight)) != 0) right = 0;
                    else if ((actions & (1 << PanUp)) != 0) up = 0;
                    else if ((actions & (1 << PanDown)) != 0) downKey = 0;
                }
                e.Pans = Drive() != before;
                (e.DriveX, e.DriveY) = (right - left, up - downKey);
                if (!e.Pans && e.Zoom == 0) return false;
                events.Add(e);
                Version++;
                return true;
            }
        }

        /// A wheel event the launcher forwards (`dy` > 0: up), numbered for the game. True: it
        /// changed what the view does.
        public bool Scroll(double dy, double time, out ushort numbered)
        {
            lock (gate)
            {
                numbered = ++number;
                if (dy == 0 || !(pointerU is >= 0 and <= 1 && pointerV is >= 0 and <= 1)) return false;
                int zoom = dy > 0 ? 1 : -1;
                if ((Actions(zoom > 0 ? ScrollUp : ScrollDown, Modifiers()) & (1 << (zoom > 0 ? ZoomIn : ZoomOut))) == 0) return false;
                events.Add(new Event { Number = numbered, Time = time, Zoom = zoom, U = pointerU, V = pointerV, DriveX = right - left, DriveY = up - downKey });
                Version++;
                return true;
            }
        }

        int Drive() => (right - left + 1) * 3 + (up - downKey + 1);

        int Actions(int key, int modifier)
        {
            int actions = 0;
            foreach (var b in bindings) if (b.Key == key && b.Modifier == modifier) actions |= 1 << b.Action;
            return actions;
        }

        int Modifiers()
        {
            int m = 0;
            if (held.Contains(LeftAlt) || held.Contains(RightAlt)) m |= Alt;
            if (held.Contains(LeftControl) || held.Contains(RightControl)) m |= Ctrl;
            if (held.Contains(LeftShift) || held.Contains(RightShift)) m |= Shift;
            if (held.Contains(CapsLockKey)) m |= CapsLock;
            if (held.Contains(BackQuote)) m |= Backtick;
            return m;
        }

        /// The frame with the events it did not take applied to its trajectory, from each one's
        /// time; the events it took are let go. `changed`: they moved it. `version`: Version as
        /// read. Pan keys held here keep panning without the window's focus (KeysWithoutFocus):
        /// the window lets them go with key ups of its own, which steer the release.
        public NativeAsyncCamera.Frame Steer(in NativeAsyncCamera.Frame f, out bool changed, out int version)
        {
            var steered = f;
            steered.Path = SteerPath(f, out changed, out version, out bool panning);
            if (panning) steered.KeysWithoutFocus = 1;
            return steered;
        }

        CameraTrajectory SteerPath(in NativeAsyncCamera.Frame f, out bool changed, out int version, out bool panning)
        {
            lock (gate)
            {
                version = Version;
                changed = panning = false;
                // Frames carry the number of the last event taken: (ushort)(taken - n) < 32768
                // for those at or before it.
                ushort taken = f.InputSequence;
                events.RemoveAll(e => (ushort)(taken - e.Number) < 32768);
                var p = f.Path;
                bool keys = (f.CameraKeys & 1) != 0, wheel = (f.CameraKeys & 2) != 0 && zoomFactor >= 1;
                panning = keys && (right != left || up != downKey);
                if (events.Count == 0 || !(p.FrameTime > 0) || f.DragButton != 0 || f.Height < 1) return p;
                // The game camera's aspect: the picture can be stretched to another (NativeAsyncCamera.Frame.RenderHeight).
                float target = p.To.Size, aspect = p.Aspect > 0 ? p.Aspect : (float)f.Width / f.Height;
                int notch = 0, turns = 0;
                foreach (var e in events)
                {
                    if (keys && e.Pans)
                    {
                        float dx = e.DriveX, dy = e.DriveY;
                        p = Rebase(p, e.Time, f.Height, q => q with { DriveX = dx, DriveY = dy, DriveFrames = dx == 0 && dy == 0 ? 0 : float.PositiveInfinity });
                        changed = true;
                    }
                    if (wheel && e.Zoom != 0)
                    {
                        // KInputController takes the wheel once a frame: the turns until the next
                        // frame are one ZoomIn or ZoomOut, by their sum's sign.
                        turns += e.Zoom;
                        int now = Math.Sign(turns);
                        if (now == notch) continue;
                        notch = now;
                        float size = now > 0 ? Math.Max(target / zoomFactor, minSize) : now < 0 ? Math.Min(target * zoomFactor, maxSize) : target;
                        float ax = float.IsFinite(e.U) ? (e.U - .5f) * 2 * aspect : 0, ay = float.IsFinite(e.V) ? (e.V - .5f) * 2 : 0;
                        float rate = zoomSpeed;
                        p = Rebase(p, e.Time, f.Height, q => q with { To = new(q.To.X, q.To.Y, size), Flight = 0, ZoomRate = rate, AnchorX = ax, AnchorY = ay });
                        changed = true;
                    }
                }
                return p;
            }
        }

        /// The trajectory from its last step at or before `time`, in the state the rule had
        /// reached there, changed by `change`; its length settled anew. At most MaxFrames steps,
        /// on an input event.
        internal static CameraTrajectory Rebase(CameraTrajectory p, double time, int height, Func<CameraTrajectory, CameraTrajectory> change)
        {
            // From the state at `time`, between two steps as At shows it, so the view does not
            // jump; a settled trajectory (past its length) goes on by the rule too, by less than
            // its epsilon a step; past MaxFrames the pose holds.
            double frames = Math.Max(0, time - p.Start) / p.FrameTime;
            int n = (int)Math.Min(Math.Floor(frames), CameraTrajectory.MaxFrames);
            float t = frames >= CameraTrajectory.MaxFrames ? 0 : (float)(frames - n);
            var s = p.Begin();
            for (int i = 1; i <= n; i++) p.Step(ref s, i <= p.DriveFrames);
            var a = s;
            if (t > 0) p.Step(ref s, n + 1 <= p.DriveFrames);
            static float Mix(float from, float to, float t) => from + (to - from) * t;
            var q = p with
            {
                Start = time,
                From = new(Mix(a.X, s.X, t), Mix(a.Y, s.Y, t), Mix(a.Size, s.Size, t)),
                SmoothDt = Mix(a.Smooth, s.Smooth, t),
                PanX = Mix(a.PanX, s.PanX, t),
                PanY = Mix(a.PanY, s.PanY, t),
                Flight = (t > 0 ? s.Flight : a.Flight) ? 1 : 0,
                DriveFrames = (float)Math.Max(0, p.DriveFrames - n - t),
            };
            q = change(q);
            return q with { Duration = q.Settle(CameraTrajectory.Epsilon(q.From.Size, height)) };
        }
    }
}
