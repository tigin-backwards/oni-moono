#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OniMoono.Host.Launcher
{
    /// The Play page's Continue (the save the main menu's Resume would load) and Load (a colony
    /// picker as the game's Load screen groups them): either starts the game straight into that
    /// save (`--load-save`, OniMoono.GameTweaks.LoadSaveAtStart). docs/LAUNCHER.md, "Continue and
    /// Load".
    internal sealed unsafe partial class LauncherWindow
    {
        /// The saves' headers, read off the window's thread once the launcher opened.
        Task<List<SaveInfo>>? saves;
        HashSet<string>? activeDlc;
        bool loadPicker;
        /// The save Play loads (Continue's or Load's), null for the main menu.
        string? playSave;
        readonly Dictionary<string, (nint Texture, int W, int H)> savePictures = new();
        readonly Dictionary<string, Task<byte[]?>> savePictureBytes = new();

        List<SaveInfo>? Saves()
        {
            saves ??= Task.Run(() => SaveFiles.All(m.C.GameSettings));
            activeDlc ??= SaveFiles.ActiveDlc(m.C.DataDir, m.C.GameSettings);
            if (!saves.IsCompleted) { ui.Animating = true; return null; }
            return saves.IsCompletedSuccessfully ? saves.Result : [];
        }

        SaveInfo? ContinueSave() => Saves() is { } all ? SaveFiles.Continue(all, activeDlc!, m.GameBuild ?? 0) : null;

        /// A save's colony picture (the PNG the game writes beside it), read off the thread.
        (nint Texture, int W, int H)? SavePicture(SaveInfo s)
        {
            if (s.Picture == null) return null;
            if (savePictures.TryGetValue(s.Picture, out var have)) return have;
            if (!savePictureBytes.TryGetValue(s.Picture, out var task))
                savePictureBytes[s.Picture] = task = Task.Run(() =>
                {
                    try { return (byte[]?)File.ReadAllBytes(s.Picture); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
                });
            if (!task.IsCompleted) { ui.Animating = true; return null; }
            var bytes = task.Result;
            int w = 0, h = 0;
            var tex = bytes != null ? g.Image(bytes, out w, out h) : 0;
            savePictures[s.Picture] = (tex, w, h);
            return savePictures[s.Picture];
        }

        static string LastPlayed(DateTime utc)
        {
            var ago = DateTime.UtcNow - utc;
            if (ago.TotalMinutes < 2) return "just now";
            if (ago.TotalHours < 1) return $"{(int)ago.TotalMinutes} minutes ago";
            if (ago.TotalDays < 1) return ago.TotalHours < 2 ? "an hour ago" : $"{(int)ago.TotalHours} hours ago";
            if (ago.TotalDays < 2) return "yesterday";
            if (ago.TotalDays < 30) return $"{(int)ago.TotalDays} days ago";
            return utc.ToLocalTime().ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
        }

        static string SaveLine(SaveInfo s) => $"Cycle {s.Cycle} · {LastPlayed(s.Written)} · {(s.SpacedOut ? "Spaced Out" : "Base game")}";

        static string ColonyName(SaveInfo s) => s.Colony.Length > 0 ? s.Colony : Path.GetFileNameWithoutExtension(s.Path);

        /// The colony card under the Play page's buttons: Continue's save.
        float ContinueCard(float x, float y, float w, SaveInfo s)
        {
            var t = g.T;
            var card = new Box(x, y, w, 112);
            g.Fill(card, t.Panel, 10);
            var pic = new Box(card.X + 12, card.Y + 12, 157, 88);
            g.Fill(pic, t.Hover, 6);
            if (SavePicture(s) is { Texture: not 0 } p)
            {
                g.PushClip(pic);
                g.Picture(p.Texture, Cover(pic, p.W, p.H));
                g.PopClip();
            }
            float tx = pic.Right + 16, tw = card.Right - 16 - tx;
            g.Text("Continue", tx, card.Y + 16, Face.Medium, 12, t.Muted);
            ui.SelectableText("sel:continue-colony", g.Fit(ColonyName(s), Face.SemiBold, 18, tw), tx, card.Y + 34, Face.SemiBold, 18, t.Text);
            ui.SelectableText("sel:continue-line", g.Fit(SaveLine(s), Face.Regular, 13, tw), tx, card.Y + 62, Face.Regular, 13, t.Text2);
            if (s.AutoSave) g.Text("Autosave", tx, card.Y + 82, Face.Regular, 12, t.Muted);
            return card.Bottom;
        }

        // ----- BRUTAL's logo (BRUTAL License §2.2: before gameplay) -----

        /// Continue and Load start the game straight into a colony, past the main menu where
        /// BrutalCredit shows BRUTAL's logo; so the Play page and the colony picker show it, the
        /// branding set's variant for the theme (white on dark, black on light), unaltered but for
        /// its scale: 178 by 42, a quarter of its size, larger than the launcher's own logo.
        readonly nint[] brutalLogos = new nint[2];
        const float BrutalW = 178, BrutalH = 42;

        void BrutalLogo(float x, float y)
        {
            int i = g.T.Dark ? 0 : 1;
            if (brutalLogos[i] == 0)
            {
                using var stream = typeof(LauncherWindow).Assembly.GetManifestResourceStream(i == 0 ? "LOGO_BRUTAL_WHT.png" : "LOGO_BRUTAL_BLK.png");
                if (stream == null) return;
                var data = new byte[stream.Length];
                stream.ReadExactly(data);
                brutalLogos[i] = g.Image(data, out _, out _);
            }
            if (brutalLogos[i] != 0) g.Picture(brutalLogos[i], new Box(x, y, BrutalW, BrutalH));
        }

        /// The colony picker: each colony folder's newest save, its other saves under it; Enter or
        /// a click loads one, Escape closes.
        void LoadDialog()
        {
            var t = g.T;
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(640, width - 80), dh = Math.Min(560, height - 80);
            var d = new Box((width - dw) / 2 + SidebarWidth / 2 - 40, (height - dh) / 2, dw, dh);
            if (d.X < 40) d = d with { X = 40 };
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, y = d.Y + 22;
            g.Text("Load a colony", x, y, Face.SemiBold, 20, t.Text);
            y += 44;
            var footer = d.Bottom - 64;
            var view = new Box(d.X + 1, y, d.W - 2, footer - y);
            var all = Saves();
            if (all == null) g.Text("Reading the saves…", x, y, Face.Regular, 14, t.Muted);
            else if (all.Count == 0) g.Text("No saves yet.", x, y, Face.Regular, 14, t.Muted);
            else
            {
                var colonies = SaveFiles.Colonies(all);
                const float colonyH = 76, saveH = 32;
                float content = colonies.Sum(c => colonyH + Math.Min(3, c.Saves.Count - 1) * saveH + 8);
                float scroll = ui.Scroll("load", view, content);
                g.PushClip(view);
                float ry = y - scroll, rw = d.W - 48 - 10;
                foreach (var (folder, list) in colonies)
                {
                    if (ry + colonyH > view.Y && ry < view.Bottom) SaveRow(new Box(x, ry, rw, colonyH - 6), list[0], main: true);
                    ry += colonyH;
                    foreach (var other in list.Skip(1).Take(3))
                    {
                        if (ry + saveH > view.Y && ry < view.Bottom) SaveRow(new Box(x + 24, ry, rw - 24, saveH - 4), other, main: false);
                        ry += saveH;
                    }
                    ry += 8;
                }
                g.PopClip();
            }
            BrutalLogo(x, footer + 11);
            if (ui.Button("load-close", new Box(d.Right - 24 - 90, footer + 14, 90, 36), "Close", Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape)) loadPicker = false;
        }

        void SaveRow(Box b, SaveInfo s, bool main)
        {
            var t = g.T;
            var why = SaveFiles.CantLoad(s, activeDlc!, m.GameBuild ?? 0);
            string id = "save:" + s.Path;
            bool clicked = why == null && ui.Clicked(id, b, group: "load", radius: 8);
            var look = UiRules.LookFor(why == null, ui.Hot == id, ui.Held(id));
            if (look is UiRules.Look.Hover or UiRules.Look.Pressed) g.Fill(b, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 8);
            var name = ColonyName(s);
            if (main)
            {
                var pic = new Box(b.X + 8, b.Y + 8, 96, 54);
                g.Fill(pic, t.Hover, 4);
                if (SavePicture(s) is { Texture: not 0 } p)
                {
                    g.PushClip(pic);
                    g.Picture(p.Texture, Cover(pic, p.W, p.H));
                    g.PopClip();
                }
                float tx = pic.Right + 14, tw = b.Right - 12 - tx;
                g.Text(g.Fit(name, Face.SemiBold, 15, tw), tx, b.Y + 12, Face.SemiBold, 15, why == null ? t.Text : t.Muted);
                g.Text(g.Fit(why ?? SaveLine(s), Face.Regular, 13, tw), tx, b.Y + 36, Face.Regular, 13, why == null ? t.Text2 : t.Amber);
            }
            else
            {
                var label = $"{(s.AutoSave ? "Autosave" : Path.GetFileNameWithoutExtension(s.Path))} · {SaveLine(s)}";
                g.Text(g.Fit(why != null ? $"{label} · {why}" : label, Face.Regular, 13, b.W - 16), b.X + 8, b.Y + (b.H - g.LineHeight(Face.Regular, 13)) / 2, Face.Regular, 13, why == null ? t.Text2 : t.Muted);
            }
            if (clicked)
            {
                loadPicker = false;
                playSave = s.Path;
                m.C.Log($"launcher: Load: {name} ({Path.GetFileName(s.Path)})");
                PressPlay();
            }
        }
    }
}
