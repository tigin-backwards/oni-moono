#nullable enable
using System;
using System.Collections.Generic;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;

namespace OniMoono.Desktop
{
    /// The sandbox's launcher moves the view on a pan key or a wheel turn itself, from the moment
    /// its window gets the event, while the game may be stopped by a collection
    /// (docs/tweaks/smooth-camera.md, "In the sandbox"). The key still goes to the game; each frame
    /// says which of the launcher's events it took (Frame.InputSequence), and the launcher applies
    /// the later ones to the frame's trajectory by ONI's camera rule (CameraTrajectory) from each
    /// event's time, so the next frame lands where the launcher is. Outside the sandbox the
    /// display thread steers itself from raw input by the C copy of this class
    /// (src/OniMoono.NativeHost/async_camera_input.h, CameraInput); keep the two in step.
    ///
    /// What a key does follows the game's input: its bindings (the keyboard controller's, sent
    /// when they change), KInputController's modifiers (the key down fires only with exactly the
    /// binding's modifiers held; the key up always) and CameraController.OnKeyDown's order (zoom
    /// before the pans). Whether keys and the wheel move the camera at all (a text field has the
    /// focus, a dialog is open, the pointer is over a panel that takes the wheel) the frame says
    /// (Frame.CameraKeys); a key the game gives to something else after all moves the view until
    /// the next frame, which corrects it.
    internal sealed class CameraSteer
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

        struct Event
        {
            public ushort Number;
            public double Time;
            public int DriveX, DriveY;  // the held pans after it (keys)
            public bool Pans;           // it changed them
            public float Zoom;          // signed wheel delta in notches, +/-1 for a zoom key
            public float U, V;          // the pointer, 0..1 from the left and the bottom (NaN: unknown)
            public int Generation;      // view that supplied the grip
            public int Button;          // GLFW's pointer button of a Grab
            public int Grab;            // a pan button (CameraController: MouseRight, MouseMiddle): +1 down, -1 up
            public float X, Y, ViewHeight; // world point gripped on down, before the render-row adjustment
        }

        readonly object gate = new();
        int[] bindings = [];
        readonly KeyState keys = new();
        float zoomFactor, minSize, maxSize, zoomSpeed;
        int left, right, up, downKey;
        ushort number;
        readonly List<Event> events = new();
        float pointerU = float.NaN, pointerV = float.NaN;
        // The pan button held (GLFW's: 1 right, 2 middle; 0 none).
        int grabButton;

        /// Changes since the last Steer (SandboxPresentServer steers again after a handover).
        public int Version { get; private set; }

        /// The game's bindings and zoom limits (op 13): count, then the count's (action, key,
        /// modifier) triples, then zoomFactor, the smallest and largest size and zoomSpeed as
        /// float bits. Null when taken, else what was wrong (nothing changes then).
        public string? SetBindings(ReadOnlySpan<int> data)
        {
            if (data.Length < 1 || data[0] is < 0 or > MostBindings || data.Length != 1 + 3 * data[0] + 4) return "a binding list out of range";
            for (int i = 0; i < data[0]; i++)
            {
                int action = data[1 + 3 * i], key = data[2 + 3 * i], modifier = data[3 + 3 * i];
                if (action is < PanUp or > ZoomOut || key is < 0 or > ScrollUp || modifier is < 0 or > 31) return "a binding out of range";
            }
            int z = 1 + 3 * data[0];
            float factor = BitConverter.Int32BitsToSingle(data[z]), min = BitConverter.Int32BitsToSingle(data[z + 1]),
                max = BitConverter.Int32BitsToSingle(data[z + 2]), speed = BitConverter.Int32BitsToSingle(data[z + 3]);
            if (!(factor >= 1 && factor <= 100) || !(min > 0 && min <= max && max < 1e6f) || !(speed >= 0 && speed < 1e6f)) return "zoom limits out of range";
            lock (gate)
            {
                bindings = data[..z].ToArray();
                (zoomFactor, minSize, maxSize, zoomSpeed) = (factor, min, max, speed);
                // As RebindControls: the keys down are let go.
                keys.Rebind();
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
                grabButton = 0;
                Version++;
            }
        }

        /// The pointer in the window (0..1 from the left and the top), for a turn's zoom anchor and
        /// a pan button's grip. True: a pan button is held, so the view follows it.
        public bool Pointer(double u, double v)
        {
            lock (gate)
            {
                (pointerU, pointerV) = ((float)u, (float)(1 - v));
                if (grabButton == 0) return false;
                Version++;
                return true;
            }
        }

        /// A key event the launcher forwards (`key`: Unity's KeyCode; `action`: GLFW's, 0 up, 1
        /// down, 2 repeat), numbered for the game. True: it changed what the view does.
        public bool Key(int key, int action, double time, out ushort numbered) => Key(key, action, ref time, out numbered, 0);

        // A pan key's up at most this long before the picture drawn last takes that picture's time.
        const double MostLead = .1;
        // The latest event time handed out (Ordered, Key).
        double latest;

        /// The time for a window event at `time`: never before the one handed out last. A pan
        /// key's up can count from a refresh ahead (Key); the game replays the events by their
        /// times (AsyncCamera.SteerByKeys), so those after it count from then on, as the launcher
        /// applied them, in order.
        public double Ordered(double time)
        {
            lock (gate) return latest = time > latest ? time : latest + 1e-6;
        }

        /// As Key, with `drawnFor`, the refresh the display thread's last picture was drawn for
        /// (0: none). That picture can be a refresh or two ahead of the key's up and showed the
        /// pans still held: a key up that changes them then counts from that refresh, so the
        /// pan's step there keeps its drive (CameraTrajectory.Releasing) and the view goes on
        /// from what was shown. Eased from the up's own time, the picture had gone a step past
        /// the released pan, 2 to 30 px. `time` becomes the time used, for the game too.
        public bool Key(int key, int action, ref double time, out ushort numbered, double drawnFor)
        {
            lock (gate)
            {
                numbered = ++number;
                if (action == 2) return false;
                bool press = action == 1;
                int actionTaken = keys.Take(bindings, key, press);
                if (actionTaken < 0) return false;
                var e = new Event { Number = numbered, Time = time, U = pointerU, V = pointerV };
                int before = Drive();
                switch (actionTaken)
                {
                    case ZoomIn: e.Zoom = 1; break;
                    case ZoomOut: e.Zoom = -1; break;
                    case PanLeft: left = press ? 1 : 0; break;
                    case PanRight: right = press ? 1 : 0; break;
                    case PanUp: up = press ? 1 : 0; break;
                    case PanDown: downKey = press ? 1 : 0; break;
                }
                e.Pans = Drive() != before;
                (e.DriveX, e.DriveY) = (right - left, up - downKey);
                if (!e.Pans && e.Zoom == 0) return false;
                if (!press && e.Pans && drawnFor > time && drawnFor - time < MostLead) e.Time = time = latest = Math.Max(latest, drawnFor);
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
                if (dy == 0 || !float.IsFinite((float)dy) || !(pointerU is >= 0 and <= 1 && pointerV is >= 0 and <= 1)) return false;
                int zoom = dy > 0 ? 1 : -1;
                if ((keys.Actions(bindings, zoom > 0 ? ScrollUp : ScrollDown) & (1 << (zoom > 0 ? ZoomIn : ZoomOut))) == 0) return false;
                events.Add(new Event { Number = numbered, Time = time, Zoom = (float)dy, U = pointerU, V = pointerV, DriveX = right - left, DriveY = up - downKey });
                Version++;
                return true;
            }
        }

        /// A pointer button the launcher forwards (`button`: GLFW's, 1 right, 2 middle; `action` 1
        /// down, 0 up), numbered for the game, with the view the display thread shows then. A pan
        /// button (CameraController.OnKeyDown: MouseRight or MouseMiddle sets panning, which drops
        /// the key pan, ONI's keyPanDelta too, until it goes up) grips the world under the pointer
        /// there: the view holds it from the button's time, not from the frame that takes it.
        /// True: it changed what the view does.
        public bool Button(int button, int action, double time, AsyncCamera.Area view, out ushort numbered, int generation = 0)
        {
            lock (gate)
            {
                numbered = ++number;
                if (button is not (1 or 2) || action is not (0 or 1)) return false;
                var e = new Event { Number = numbered, Time = time, U = pointerU, V = pointerV, Generation = generation };
                if (action == 1)
                {
                    if (grabButton != 0 || !view.Valid || !(pointerU is >= 0 and <= 1 && pointerV is >= 0 and <= 1)) return false;
                    grabButton = button;
                    (e.Grab, e.Button) = (1, button);
                    (e.X, e.Y, e.ViewHeight) = (view.Left + pointerU * view.Width, view.Bottom + pointerV * view.Height, view.Height);
                }
                else
                {
                    if (grabButton != button) return false;
                    grabButton = 0;
                    (e.Grab, e.Button) = (-1, button);
                }
                (e.DriveX, e.DriveY) = (right - left, up - downKey);
                events.Add(e);
                Version++;
                return true;
            }
        }

        int Drive() => (right - left + 1) * 3 + (up - downKey + 1);

        // The launcher steers a key immediately. The game must replay the same action
        // even if the modifiers have changed by the time it takes the frame.
        internal sealed class KeyState
        {
            readonly HashSet<int> held = new();
            readonly Dictionary<int, int> down = new();

            public void Rebind() => down.Clear();

            public int Take(ReadOnlySpan<int> bindings, int key, bool press)
            {
                int actions;
                if (press)
                {
                    held.Add(key);
                    actions = Actions(bindings, key);
                    if (!down.TryAdd(key, actions)) return -1;
                    // CameraController.OnKeyDown takes zoom before pan.
                    if ((actions & (1 << ZoomIn)) != 0) return ZoomIn;
                    if ((actions & (1 << ZoomOut)) != 0) return ZoomOut;
                }
                else
                {
                    held.Remove(key);
                    // The release belongs to the binding of the press.
                    if (!down.Remove(key, out actions)) return -1;
                }
                if ((actions & (1 << PanLeft)) != 0) return PanLeft;
                if ((actions & (1 << PanRight)) != 0) return PanRight;
                if ((actions & (1 << PanUp)) != 0) return PanUp;
                if ((actions & (1 << PanDown)) != 0) return PanDown;
                return -1;
            }

            // Count, then (action, key, modifier) triples from CameraBindings.
            public int Actions(ReadOnlySpan<int> bindings, int key)
            {
                if (bindings.IsEmpty) return 0;
                int actions = 0, modifier = Modifiers();
                for (int i = 1; i <= 3 * bindings[0]; i += 3)
                    if (bindings[i + 1] == key && bindings[i + 2] == modifier) actions |= 1 << bindings[i];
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
        }

        /// The frame with the events it did not take applied to its trajectory, from each one's
        /// time; the events it took are let go. `changed`: they moved it. `version`: Version as
        /// read. Pan keys held here keep panning without the window's focus (KeysWithoutFocus):
        /// the window lets them go with key ups of its own, which steer the release.
        public NativeAsyncCamera.Frame Steer(in NativeAsyncCamera.Frame f, out bool changed, out int version)
        {
            var steered = f;
            steered.Path = SteerPath(f, out changed, out version, out bool panning, out var grab);
            if (panning) steered.KeysWithoutFocus = 1;
            if (grab.Button >= 0)
            {
                // A pan button the frame did not take: the display holds its grip under the pointer
                // (the thread's own drag); one let go ends the frame's hold of the view.
                (steered.DragButton, steered.AnchorX, steered.AnchorY) = (grab.Button, grab.X, grab.Y);
                if (grab.Released) steered.ReleaseSequence = f.ReleaseSequence + 1;
            }
            return steered;
        }

        // The grip SteerPath leaves the frame with: Button -1 leaves the frame's own; 0 none.
        readonly record struct Gripped(int Button, float X, float Y, bool Released);

        CameraTrajectory SteerPath(in NativeAsyncCamera.Frame f, out bool changed, out int version, out bool panning, out Gripped grab)
        {
            lock (gate)
            {
                version = Version;
                changed = panning = false;
                grab = new(-1, 0, 0, false);
                // Frames carry the number of the last event taken: (ushort)(taken - n) < 32768
                // for those at or before it.
                ushort taken = f.InputSequence;
                events.RemoveAll(e => (ushort)(taken - e.Number) < 32768);
                var p = f.Path;
                bool keys = (f.CameraKeys & 1) != 0, wheel = (f.CameraKeys & 2) != 0 && zoomFactor >= 1;
                panning = keys && (right != left || up != downKey);
                if ((events.Count == 0 && (f.DragButton == 0 || grabButton == 0)) || !(p.FrameTime > 0) || f.Height < 1) return p;
                // A frame that took a pan button down follows the pointer (the display thread's
                // drag) until the button's up; only that up steers it.
                bool gripped = f.DragButton != 0;
                // A frame that took the down also carries any correction at the world bounds.
                float gripX = f.AnchorX, gripY = f.AnchorY;
                float row = f.RenderHeight > 0 ? 1f / f.RenderHeight : 0;
                // The game camera's aspect: the picture can be stretched to another (NativeAsyncCamera.Frame.RenderHeight).
                float target = p.To.Size, aspect = p.Aspect > 0 ? p.Aspect : (float)f.Width / f.Height;
                int notch = 0;
                float turns = 0;
                foreach (var e in events)
                {
                    if (e.Grab != 0 && e.Generation != f.Generation) continue;
                    if (keys && e.Grab > 0 && !gripped)
                    {
                        // CameraController: panning drops the key pan and what it had left.
                        p = Rebase(p, e.Time, f.Height, q => q with { DriveX = 0, DriveY = 0, DriveFrames = 0, PanX = 0, PanY = 0, Flight = 0 });
                        gripped = changed = true;
                        // The display thread's drag button: Windows' VK_RBUTTON or VK_MBUTTON, as the game's grip.
                        (gripX, gripY) = (e.X, e.Y - row * e.ViewHeight);
                        grab = new(e.Button == 1 ? 2 : 4, gripX, gripY, false);
                        continue;
                    }
                    if (e.Grab < 0 && gripped)
                    {
                        // From the view's center where the button went up, with the pans held then.
                        float dx = keys ? e.DriveX : 0, dy = keys ? e.DriveY : 0;
                        float x = gripX, y = gripY, u = e.U, v = e.V - row, ratio = aspect;
                        p = Rebase(p, e.Time, f.Height, q => q.AtGrip(x, y, u, v, ratio) with
                        {
                            PanX = 0,
                            PanY = 0,
                            Flight = 0,
                            DriveX = dx,
                            DriveY = dy,
                            DriveFrames = dx == 0 && dy == 0 ? 0 : float.PositiveInfinity,
                        });
                        gripped = false;
                        changed = true;
                        // The display can have held the grip even if no game frame took the down.
                        grab = new(0, 0, 0, true);
                        continue;
                    }
                    if (!gripped && keys && e.Pans)
                    {
                        p = p.WithKeys(e.Time, f.Height, e.DriveX, e.DriveY);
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
                        p = p.WithZoom(e.Time, f.Height, ax, ay, size, zoomSpeed);
                        changed = true;
                    }
                }
                if (gripped && grabButton != 0 && float.IsFinite(pointerU) && float.IsFinite(pointerV))
                {
                    // The grip under the pointer, as the display thread's own drag holds it; for a
                    // window without the pointer button's state (posted input), the trajectory too.
                    p = p.AtGrip(gripX, gripY, pointerU, pointerV - row, aspect) with
                    {
                        PanX = 0,
                        PanY = 0,
                        DriveX = 0,
                        DriveY = 0,
                        DriveFrames = 0,
                        Flight = 0,
                    };
                    p = p with { Duration = p.Settle(CameraTrajectory.Epsilon(p.From.Size, f.Height)) };
                    changed = true;
                }
                return p;
            }
        }

        /// CameraTrajectory.Rebase: the trajectory from its state at `time`, changed by `change`.
        internal static CameraTrajectory Rebase(CameraTrajectory p, double time, int height, Func<CameraTrajectory, CameraTrajectory> change) =>
            p.Rebase(time, height, change);
    }
}
