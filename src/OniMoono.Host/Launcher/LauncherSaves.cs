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
        /// The saves' headers, read off the window's thread once the launcher opened, with the
        /// DLC that is on and the Load picker's colonies made from them there too.
        Task<(List<SaveInfo> All, HashSet<string> ActiveDlc, LoadList Load)>? saves;
        HashSet<string>? activeDlc;
        bool loadPicker;
        /// The save Play loads (Continue's or Load's), null for the main menu.
        string? playSave;
        /// The colony pictures as textures, by file and size (the list's thumbnail, the card's
        /// picture), with when each was last drawn; and the ones being read and decoded.
        readonly Dictionary<(string Path, bool Thumb), (nint Texture, int W, int H, long Seen)> savePictures = new();
        readonly Dictionary<string, (Task<DecodedPicture?> Task, long Asked)> savePictureDecodes = new();
        /// The Load picker: its colonies, the search, the colonies open.
        LoadList? loadList;
        string loadSearch = "", loadShownFor = "";
        List<LoadColony> loadShown = [];
        LoadList? loadShownOf;
        readonly HashSet<string> loadOpen = new();
        /// The picker opens this frame: its search takes the typing.
        bool loadOpening;

        List<SaveInfo>? Saves()
        {
            if (saves == null)
            {
                uint build = m.GameBuild ?? 0;
                newestPicture = Task.Run(() => SaveFiles.NewestHasPicture(m.C.GameSettings));
                saves = Task.Run(() =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    LauncherTrace.Slow();
                    var all = SaveFiles.All(m.C.GameSettings);
                    var dlc = SaveFiles.ActiveDlc(m.C.DataDir, m.C.GameSettings);
                    var load = new LoadList(all, dlc, build);
                    m.C.Log($"launcher: the saves read ({all.Count} saves, {load.Colonies.Count} colonies, {sw.Elapsed.TotalMilliseconds:F0} ms, in the background)");
                    return (all, dlc, load);
                });
            }
            if (!saves.IsCompleted) { ui.Animating = true; return null; }
            if (!saves.IsCompletedSuccessfully)
            {
                activeDlc ??= [];
                return [];
            }
            activeDlc ??= saves.Result.ActiveDlc;
            loadList ??= saves.Result.Load;
            return saves.Result.All;
        }

        /// The saves are still being read, and a colony's picture will come with them (told from
        /// the listing, some ms, begun with the read before the window shows).
        bool PictureComing => Saves() == null && newestPicture is { } p && (!p.Wait(100) || p.Result);
        Task<bool>? newestPicture;

        SaveInfo? ContinueSave() => Saves() is { } all ? SaveFiles.Continue(all, activeDlc!, m.GameBuild ?? 0) : null;

        /// At most this many pictures read and decoded at once (a fast scroll past many colonies
        /// doesn't queue a decode for each), and textures kept beyond those drawn recently.
        const int PictureDecodes = 4, PicturesKept = 64;

        /// A save's colony picture (the PNG the game writes beside it), read and decoded off the
        /// window's thread when it is first drawn: the frame only uploads it.
        (nint Texture, int W, int H)? SavePicture(SaveInfo s, bool thumb)
        {
            if (s.Picture == null) return null;
            long now = Environment.TickCount64;
            if (savePictures.TryGetValue((s.Picture, thumb), out var have))
            {
                savePictures[(s.Picture, thumb)] = have with { Seen = now };
                return (have.Texture, have.W, have.H);
            }
            if (!savePictureDecodes.TryGetValue(s.Picture, out var decode))
            {
                if (savePictureDecodes.Count(d => !d.Value.Task.IsCompleted) >= PictureDecodes) { ui.Animating = true; return null; }
                var path = s.Picture;
                decode = (Task.Run(() =>
                {
                    try { return DecodedPicture.From(File.ReadAllBytes(path)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
                }), now);
            }
            savePictureDecodes[s.Picture] = decode with { Asked = now };
            if (!decode.Task.IsCompleted) { ui.Animating = true; return null; }
            var picture = decode.Task.IsCompletedSuccessfully ? decode.Task.Result : null;
            var pixels = picture == null ? default : thumb ? picture.Thumb : picture.Full;
            var made = (picture == null ? 0 : g.Texture(pixels), pixels.W, pixels.H, now);
            savePictures[(s.Picture, thumb)] = made;
            if (!thumb && picture != null) litParts[s.Picture] = picture.Lit;
            // (The other size is made from the same decode when it is asked for next.)
            if (savePictures.ContainsKey((s.Picture, !thumb))) savePictureDecodes.Remove(s.Picture);
            return (made.Item1, made.W, made.H);
        }

        /// Each full picture's part that isn't black (DecodedPicture.Lit), by path.
        readonly Dictionary<string, Box> litParts = new();

        /// A colony's picture over `b` by its lit part: none of its black edges where it has enough
        /// else, not enlarged so far that it blurs, and never short of `b`.
        static Box CoverLit(Box b, int w, int h, Box lit)
        {
            float cover = Math.Max(b.W / w, b.H / h);
            float scale = Math.Clamp(Math.Max(b.W / lit.W, b.H / lit.H), cover, Math.Max(cover, 2.4f));
            // (Its middle a little high: the page's color comes up from below.)
            float x = b.X + b.W / 2 - (lit.X + lit.W / 2) * scale, y = b.Y + b.H * 0.42f - (lit.Y + lit.H / 2) * scale;
            return new Box(Math.Clamp(x, b.Right - w * scale, b.X), Math.Clamp(y, b.Bottom - h * scale, b.Y), w * scale, h * scale);
        }

        /// After a frame: decodes no row asked for since they began (scrolled past) are dropped,
        /// and textures not drawn for a second go once there are many.
        void ForgetSavePictures()
        {
            long now = Environment.TickCount64;
            if (savePictureDecodes.Count > 0)
                foreach (var (path, d) in savePictureDecodes.Where(d => d.Value.Task.IsCompleted && now - d.Value.Asked > 1000).ToList())
                    savePictureDecodes.Remove(path);
            if (savePictures.Count > PicturesKept)
                foreach (var (key, p) in savePictures.Where(p => now - p.Value.Seen > 1000).ToList())
                {
                    if (p.Texture != 0) g.Destroy(p.Texture);
                    savePictures.Remove(key);
                }
        }

        static string LastPlayed(DateTime utc)
        {
            var ago = DateTime.UtcNow - utc;
            if (ago.TotalMinutes < 2) return L("JUST_NOW");
            if (ago.TotalHours < 1) return L("MINUTES_AGO", (int)ago.TotalMinutes);
            if (ago.TotalDays < 1) return ago.TotalHours < 2 ? L("AN_HOUR_AGO") : L("HOURS_AGO", (int)ago.TotalHours);
            if (ago.TotalDays < 2) return L("YESTERDAY");
            if (ago.TotalDays < 30) return L("DAYS_AGO", (int)ago.TotalDays);
            return LauncherText.Date(utc.ToLocalTime());
        }

        static string SaveLine(SaveInfo s) => $"{L("CYCLE", s.Cycle)} · {LastPlayed(s.Written)} · {(s.SpacedOut ? L("SPACED_OUT") : L("BASE_GAME"))}";

        static string ColonyName(SaveInfo s) => s.Colony.Length > 0 ? s.Colony : Path.GetFileNameWithoutExtension(s.Path);

        void Continue(SaveInfo s)
        {
            playSave = s.Path;
            m.C.Log($"launcher: Continue: {ColonyName(s)} ({Path.GetFileName(s.Path)})");
            PressPlay();
        }

        /// The colony card under the Play page's buttons: Continue's save; a click on it continues,
        /// as the Continue button does.
        float ContinueCard(float x, float y, float w, SaveInfo s)
        {
            var t = g.T;
            var card = new Box(x, y, w, 112);
            bool click = ui.Clicked("continue-card", card, group: "cards", radius: 10);
            var look = UiRules.LookFor(true, ui.Hot == "continue-card", ui.Held("continue-card"));
            g.Frame(card, look == UiRules.Look.Normal ? t.Panel : t.Control, look switch { UiRules.Look.Hover => t.Hover, UiRules.Look.Pressed => t.Selected, _ => t.Panel }, 10);
            var pic = new Box(card.X + 12, card.Y + 12, 157, 88);
            g.Fill(pic, t.Hover, 6);
            if (SavePicture(s, thumb: false) is { Texture: not 0 } p)
            {
                g.PushClip(pic);
                g.Picture(p.Texture, Cover(pic, p.W, p.H));
                g.PopClip();
            }
            float tx = pic.Right + 16, tw = card.Right - 16 - tx;
            g.Text(g.Fit(L("CONTINUE"), Face.Medium, 12, tw), tx, card.Y + 16, Face.Medium, 12, t.Muted);
            g.Text(g.Fit(ColonyName(s), Face.SemiBold, 18, tw), tx, card.Y + 34, Face.SemiBold, 18, t.Text);
            g.Text(g.Fit(SaveLine(s), Face.Regular, 13, tw), tx, card.Y + 62, Face.Regular, 13, t.Text2);
            if (s.AutoSave) g.Text(L("AUTOSAVE"), tx, card.Y + 82, Face.Regular, 12, t.Muted);
            if (click) Continue(s);
            ForgetSavePictures();
            return card.Bottom;
        }

        /// Continue's colony as the page's picture: from the page's top, as wide as the page, fading
        /// into it, with its name and its line on the faded part. Only a picture: Continue is a button.
        /// The y under it.
        float ColonyHero(Box main, SaveInfo s, int cards)
        {
            var t = g.T;
            float bottom = HeroBottom(cards);
            var hero = new Box(main.X, Top, main.W, bottom - Top);
            float x = main.X + 36, right = main.Right - 36, nameY = bottom - 74;
            if (SavePicture(s, thumb: false) is { Texture: not 0 } p)
            {
                g.PushClip(hero);
                // (It fades in once it is read; at once where the system asks for less motion.)
                if (heroShown != s.Picture && !capturing) ui.Animate("hero:" + s.Picture, 0);
                heroShown = s.Picture;
                g.Picture(p.Texture, CoverLit(hero, p.W, p.H, litParts.GetValueOrDefault(s.Picture!, new Box(0, 0, p.W, p.H))), capturing ? 1 : ui.Animate("hero:" + s.Picture, 1, 260));
                g.PopClip();
            }
            // The page's color over it, whole where the text starts.
            var fade = new Box(hero.X, hero.Y + hero.H * 0.3f, hero.W, hero.H * 0.7f + 1);
            g.FadeDown(fade, t.Window, Math.Clamp((nameY - 8 - fade.Y) / fade.H, 0.1f, 1f));
            float tw = right - x;
            ui.SelectableText("sel:play-heading", g.Fit(ColonyName(s), Face.SemiBold, 34, tw), x, nameY, Face.SemiBold, 34, t.Text);
            ui.SelectableText("sel:play-save", g.Fit(SaveLine(s) + (s.AutoSave ? " · " + L("AUTOSAVE") : ""), Face.Regular, 14, tw), x, nameY + 44, Face.Regular, 14, t.Text2);
            ForgetSavePictures();
            return bottom;
        }

        /// The picture's bottom. What the page keeps under it: Play's row, its cards and the version
        /// line. Room for two cards from the start, so the page stays put when a check's card comes.
        float HeroBottom(int cards) => Math.Clamp(height - 156 - 74 * Math.Max(2, cards), 200, 720);

        /// The colony picture the page last drew (its fade-in runs once a picture).
        string? heroShown;

        const float ColonyRowH = 76, SaveRowH = 36;

        /// The colony picker: a search by colony name (it has the typing as the picker opens),
        /// then one row per colony, last played first; a click, Enter or Space opens it to list its
        /// saves (newest first) and closes it again, Right and Left too; several can be open. A
        /// click or Enter on a save loads it. Only the rows in view are laid out and drawn. Escape
        /// clears the search, then closes. No hints: the chevrons and each save's Load say it.
        void LoadDialog()
        {
            var t = g.T;
            g.Fill(new Box(0, 0, width, height), Rgba.Hex(0x000000, t.Dark ? 0.55f : 0.35f));
            float dw = Math.Min(640, width - 80), dh = Math.Min(620, height - 80);
            var d = new Box((width - dw) / 2 + SidebarWidth / 2 - 40, (height - dh) / 2, dw, dh);
            if (d.X < 40) d = d with { X = 40 };
            g.Frame(d, t.Border, t.Window, 12);
            float x = d.X + 24, y = d.Y + 22, w = d.W - 48;
            ui.SelectableText("sel:load-heading", L("LOAD_TITLE"), x, y, Face.SemiBold, 20, t.Text);
            Saves();
            // "214 colonies · 5,012 saves", or "12 of 214 colonies" while a search is typed (the
            // count as last drawn: the list filters below).
            if (loadList is { Colonies.Count: > 0 } counted)
            {
                static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
                var count = loadSearch.Trim().Length > 0 && loadShownOf == counted && loadShownFor == loadSearch.Trim()
                    ? L("COLONIES_SHOWN", N(loadShown.Count), N(counted.Colonies.Count))
                    : $"{(counted.Colonies.Count == 1 ? L("COLONY_ONE") : L("COLONIES", N(counted.Colonies.Count)))} · {(counted.Source.Count == 1 ? L("SAVE_ONE") : L("SAVES", N(counted.Source.Count)))}";
                var (cw, _) = g.Measure(count, Face.Regular, 13);
                ui.SelectableText("sel:load-count", count, x + w - cw, y + 6, Face.Regular, 13, t.Muted);
            }
            y += 42;
            if (loadOpening) { ui.FocusField("load-search"); loadOpening = false; }
            // Escape: the search's text first (as the Mods page's search clears it), then the dialog.
            bool clearsSearch = ui.Focus == "load-search" && loadSearch.Length > 0;
            ui.Field("load-search", new Box(x, y, w, 38), ref loadSearch, L("SEARCH_COLONIES"), out _, search: true);
            // Down from the search: to the first colony.
            if (ui.Focus == "load-search" && ui.Key(Sdl.KeyDown) && loadShown.Count > 0 && loadShownOf == loadList) ui.FocusTo(loadShown[0].Id);
            y += 50;
            var footer = d.Bottom - 64;
            var view = new Box(d.X + 1, y, d.W - 2, footer - y);
            if (loadList == null) ui.SelectableText("sel:load-reading", L("READING_SAVES"), x, y, Face.Regular, 14, t.Muted);
            else if (loadList.Colonies.Count == 0) ui.SelectableText("sel:load-empty", L("NO_SAVES"), x, y, Face.Regular, 14, t.Muted);
            else ColonyList(loadList, view, x, w);
            float closeW = ui.Width(L("CLOSE"), 90);
            if (ui.Button("load-close", new Box(d.Right - 24 - closeW, footer + 14, closeW, 36), L("CLOSE"), Ui.ButtonKind.Quiet) || ui.Key(Sdl.KeyEscape) && !clearsSearch)
            {
                loadPicker = false;
                loadSearch = "";
                loadOpen.Clear();
                ui.ResetScroll("load");
            }
            ForgetSavePictures();
        }

        /// The colonies the search leaves, their open ones' saves under them: each row's place
        /// is counted (fixed heights), only those in the view are drawn; the rows just past the
        /// view and the focused one register for the keyboard too, so that the arrows reach past
        /// the view's edge (the view scrolls to them).
        void ColonyList(LoadList list, Box view, float x, float w)
        {
            var t = g.T;
            ui.TreeGroups.Add("load");
            var q = loadSearch.Trim();
            if (q != loadShownFor || loadShownOf != list)
            {
                loadShownOf = list;
                loadShown = q.Length == 0 ? list.Colonies : list.Colonies.Where(c => c.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
                if (q != loadShownFor) ui.ResetScroll("load");
                loadShownFor = q;
            }
            if (loadShown.Count == 0)
            {
                ui.SelectableText("sel:load-none", $"No colony is named like “{q}”.", x, view.Y, Face.Regular, 14, t.Muted, w);
                return;
            }
            float content = 8;
            foreach (var c in loadShown) content += ColonyRowH + (loadOpen.Contains(c.Folder) ? c.Saves.Count * SaveRowH + 6 : 0);
            float scroll = ui.Scroll("load", view, content);
            float rw = content > view.H ? w - 10 : w;
            g.PushClip(view);
            // A tree for screen readers: the colonies, their saves under them while open.
            ui.Group("load-tree", AxRole.Tree, view);
            // The keyboard's row, when it is one of the picker's (drawn or not).
            (LoadColony C, int Save)? focus = ui.KeyFocus != null && list.Rows.TryGetValue(ui.KeyFocus, out var f) ? f : null;
            // The last focusable row above the view (registered before the first one drawn), and
            // whether the first one below it is registered yet.
            (string Id, Box B)? before = null;
            bool drawn = false, after = false;
            string? registered = null;
            void Register(string id, Box b)
            {
                if (id == registered) return;
                ui.Focusable(id, b, "load", radius: 8);
                registered = id;
                // (Undrawn, so named here: the keyboard's focus may be on it.)
                if (list.Rows.TryGetValue(id, out var r)) MarkLoadRow(id, r.C, r.Save);
            }
            // An undrawn row: kept as `before` above the view, registered as the first one below
            // it, and the focused one wherever it is.
            void Undrawn(string id, Box b)
            {
                bool isFocus = id == ui.KeyFocus;
                if (b.Bottom <= view.Y)
                {
                    if (isFocus) Register(id, b);
                    before = (id, b);
                }
                else if (drawn && !after) { Register(id, b); after = true; }
                else if (isFocus) Register(id, b);
            }
            void Drawn()
            {
                if (!drawn && before is { } bf) Register(bf.Id, bf.B);
                drawn = true;
            }
            (LoadColony C, int Save)? keyed = null;
            float ry = view.Y - scroll;
            int position = 0;
            foreach (var c in loadShown)
            {
                position++;
                bool open = loadOpen.Contains(c.Folder);
                var row = new Box(x, ry, rw, ColonyRowH - 6);
                bool inView = ry + ColonyRowH > view.Y && ry < view.Bottom;
                float p = open ? 1 : 0;
                if (inView)
                {
                    Drawn();
                    p = ui.Animate("load-open:" + c.Folder, p, 180);
                    if (ColonyRow(row, c, p, position, loadShown.Count))
                    {
                        keyed = (c, -1);
                        if (open) loadOpen.Remove(c.Folder);
                        else loadOpen.Add(c.Folder);
                        m.C.Log($"launcher: Load: {c.Name} {(open ? "closed" : "opened")}");
                    }
                    registered = c.Id;
                }
                else Undrawn(c.Id, row);
                ry += ColonyRowH;
                if (p <= 0) continue;
                // Its saves: those in the view (in the part shown while it opens or closes).
                float area = c.Saves.Count * SaveRowH * p, top = ry;
                if (ry < view.Bottom && ry + area > view.Y)
                {
                    int first = Math.Max(0, (int)((view.Y - top) / SaveRowH)), last = Math.Min(c.Saves.Count - 1, (int)((Math.Min(view.Bottom, top + area) - top) / SaveRowH));
                    if (open)
                    {
                        // The loadable rows just outside the drawn ones, and the focused one.
                        if (focus is { } fc && fc.C == c && fc.Save >= 0 && fc.Save < first) Register(c.SaveIds[fc.Save], SaveBox(c, top, fc.Save, x, rw));
                        int up = c.Loadable(first - 1, -1);
                        if (up >= 0) before = (c.SaveIds[up], SaveBox(c, top, up, x, rw));
                    }
                    g.PushClip(new Box(view.X, top, view.W, area));
                    for (int i = first; i <= last; i++)
                    {
                        if (open && c.Why[i] == null) Drawn();
                        if (SaveRow(SaveBox(c, top, i, x, rw), c, i, interactive: open)) keyed = (c, i);
                        if (open && c.Why[i] == null) registered = c.SaveIds[i];
                    }
                    g.PopClip();
                    if (open)
                    {
                        int down = c.Loadable(last + 1, 1);
                        if (down >= 0 && drawn && !after) { Register(c.SaveIds[down], SaveBox(c, top, down, x, rw)); after = true; }
                        if (focus is { } fc2 && fc2.C == c && fc2.Save > last) Register(c.SaveIds[fc2.Save], SaveBox(c, top, fc2.Save, x, rw));
                    }
                }
                else if (open)
                {
                    // All above the view or all below it: its last loadable save is `before`,
                    // its first the row after; the focused one registers where it is.
                    if (top + area <= view.Y)
                    {
                        if (focus is { } fc && fc.C == c && fc.Save >= 0) Register(c.SaveIds[fc.Save], SaveBox(c, top, fc.Save, x, rw));
                        int lastLoad = c.Loadable(c.Saves.Count - 1, -1);
                        if (lastLoad >= 0) before = (c.SaveIds[lastLoad], SaveBox(c, top, lastLoad, x, rw));
                    }
                    else
                    {
                        int firstLoad = c.Loadable(0, 1);
                        if (firstLoad >= 0 && drawn && !after) { Register(c.SaveIds[firstLoad], SaveBox(c, top, firstLoad, x, rw)); after = true; }
                        if (focus is { } fc && fc.C == c && fc.Save >= 0) Register(c.SaveIds[fc.Save], SaveBox(c, top, fc.Save, x, rw));
                    }
                }
                ry += area + 6 * p;
            }
            ui.EndGroup();
            g.PopClip();
            // Right opens the focused colony (on an open one: to its first save), Left closes it
            // (on a save: to its colony), as a tree's arrows do.
            if (focus is { } at && !ui.Editing)
            {
                bool right = ui.Key(Sdl.KeyRight), left = ui.Key(Sdl.KeyLeft);
                var c = at.C;
                if (right && at.Save < 0)
                {
                    if (!loadOpen.Contains(c.Folder)) { loadOpen.Add(c.Folder); m.C.Log($"launcher: Load: {c.Name} opened"); }
                    else if (c.Loadable(0, 1) is >= 0 and var i) ui.FocusTo(c.SaveIds[i]);
                }
                else if (left && at.Save < 0 && loadOpen.Remove(c.Folder)) m.C.Log($"launcher: Load: {c.Name} closed");
                else if (left && at.Save >= 0) ui.FocusTo(c.Id);
            }
            if (keyed is { Save: >= 0 } chosen)
            {
                var s = chosen.C.Saves[chosen.Save];
                loadPicker = false;
                playSave = s.Path;
                m.C.Log($"launcher: Load: {chosen.C.Name} ({Path.GetFileName(s.Path)})");
                PressPlay();
            }
        }

        static Box SaveBox(LoadColony c, float top, int i, float x, float rw) => new(x + 32, top + i * SaveRowH, rw - 32, SaveRowH - 4);

        /// A Load picker row for screen readers: a colony (open or closed, its place among those
        /// shown) or one of its saves (under it; one the game wouldn't load disabled).
        void MarkLoadRow(string id, LoadColony c, int save)
        {
            if (ui.Ax == null) return;
            if (save < 0)
            {
                ui.Mark(id, AxRole.TreeItem, label: c.Name, expanded: loadOpen.Contains(c.Folder), level: 1, pos: loadShown.IndexOf(c) + 1, size: loadShown.Count);
                return;
            }
            var s = c.Saves[save];
            ui.Mark(id, AxRole.TreeItem, label: $"{(s.AutoSave ? L("AUTOSAVE") : Path.GetFileNameWithoutExtension(s.Path))} · {L("CYCLE", s.Cycle)} · {LastPlayed(s.Written)}",
                parent: c.Id, level: 2, pos: save + 1, size: c.Saves.Count, description: c.Why[save],
                // (Selected where the keyboard is: UI Automation then offers a save's Select, its
                // press; a tree item has no Invoke there.)
                selected: ui.KeyFocus == id);
        }

        /// A colony's row: its newest save's picture, name, cycle, when it was last played, its
        /// DLC and how many saves it has, and a chevron that turns as it opens (`open`, 0 to 1).
        /// True when clicked (or Enter or Space).
        bool ColonyRow(Box b, LoadColony c, float open, int pos, int count)
        {
            var t = g.T;
            var s = c.Saves[0];
            bool clicked = ui.Clicked(c.Id, b, group: "load", radius: 8);
            ui.Mark(c.Id, AxRole.TreeItem, label: c.Name, expanded: loadOpen.Contains(c.Folder), level: 1, pos: pos, size: count);
            var look = UiRules.LookFor(true, ui.Hot == c.Id, ui.Held(c.Id));
            if (look is UiRules.Look.Hover or UiRules.Look.Pressed) g.Fill(b, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 8);
            // The chevron at the left: right (closed) turning down (open).
            float cx = b.X + 16, cy = b.Y + b.H / 2, a = open * MathF.PI / 2;
            (float, float) Turn(float px, float py) => (cx + px * MathF.Cos(a) - py * MathF.Sin(a), cy + px * MathF.Sin(a) + py * MathF.Cos(a));
            Span<(float, float)> chevron = [Turn(-2, -5), Turn(3, 0), Turn(-2, 5)];
            g.Stroke(chevron, 1.6f, look == UiRules.Look.Normal ? t.Text2 : t.Text);
            var pic = new Box(b.X + 32, b.Y + 8, 96, 54);
            g.Fill(pic, t.Hover, 4);
            if (SavePicture(s, thumb: true) is { Texture: not 0 } p)
            {
                g.PushClip(pic);
                g.Picture(p.Texture, Cover(pic, p.W, p.H));
                g.PopClip();
            }
            // "25 saves" at the right.
            var saves = c.Saves.Count == 1 ? L("SAVE_ONE") : L("SAVES", c.Saves.Count.ToString("N0", CultureInfo.InvariantCulture));
            var (sw, sh) = g.Measure(saves, Face.Regular, 13);
            g.Text(saves, b.Right - 12 - sw, b.Y + (b.H - sh) / 2, Face.Regular, 13, t.Text2);
            float tx = pic.Right + 14, tw = b.Right - 12 - sw - 16 - tx;
            // A colony none of whose saves the game would load says why (its newest's reason).
            var why = c.Loads ? null : c.Why[0];
            g.Text(g.Fit(c.Name, Face.SemiBold, 15, tw), tx, b.Y + 12, Face.SemiBold, 15, why == null ? t.Text : t.Muted);
            g.Text(g.Fit(why ?? SaveLine(s), Face.Regular, 13, tw), tx, b.Y + 36, Face.Regular, 13, why == null ? t.Text2 : t.Amber);
            return clicked;
        }

        /// One of an open colony's saves: Autosave or its file's name, its cycle and when it was
        /// written, and Load at its right (brighter when hovered); one the game wouldn't load says
        /// why in amber and takes no click. True when clicked (or Enter).
        bool SaveRow(Box b, LoadColony c, int i, bool interactive)
        {
            var t = g.T;
            var s = c.Saves[i];
            var why = c.Why[i];
            string id = c.SaveIds[i];
            bool clicked = false;
            if (why == null && interactive) clicked = ui.Clicked(id, b, group: "load", radius: 8);
            else ui.Boxes[id] = b;
            // (While a colony closes its saves go by undrawn for screen readers.)
            if (interactive)
            {
                ui.Mark(id, AxRole.TreeItem, box: b, disabled: why != null);
                MarkLoadRow(id, c, i);
            }
            var look = UiRules.LookFor(why == null && interactive, ui.Hot == id, ui.Held(id));
            if (look is UiRules.Look.Hover or UiRules.Look.Pressed) g.Fill(b, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 8);
            // A loadable save shows what its click does: Load at its right, brighter when hovered.
            float textW = b.W - 16, ty = b.Y + (b.H - g.LineHeight(Face.Regular, 13)) / 2;
            if (why == null && interactive)
            {
                var (lw, lh) = g.Measure(L("LOAD"), Face.Medium, 13);
                var chip = new Box(b.Right - lw - 28, b.Y + (b.H - 24) / 2, lw + 20, 24);
                bool lit = look != UiRules.Look.Normal || ui.Focused(id);
                g.Fill(chip, lit ? t.Selected : t.Hover, 6);
                ui.Quiet(true);
                g.Text(L("LOAD"), chip.X + 10, chip.Y + (chip.H - lh) / 2, Face.Medium, 13, lit ? t.Text : t.Text2);
                ui.Quiet(false);
                textW = chip.X - b.X - 16;
            }
            var label = $"{(s.AutoSave ? L("AUTOSAVE") : Path.GetFileNameWithoutExtension(s.Path))} · {L("CYCLE", s.Cycle)} · {LastPlayed(s.Written)}";
            if (why == null) g.Text(g.Fit(label, Face.Regular, 13, textW), b.X + 8, ty, Face.Regular, 13, interactive ? t.Text2 : t.Muted);
            else
            {
                // The reason in amber after the save's line (the line cut first).
                var reason = " · " + why;
                var (rw, _) = g.Measure(reason, Face.Regular, 13);
                var fitted = g.Fit(label, Face.Regular, 13, Math.Max(40, textW - rw));
                var (lw2, _) = g.Measure(fitted, Face.Regular, 13);
                g.Text(fitted, b.X + 8, ty, Face.Regular, 13, t.Muted);
                g.Text(g.Fit(reason, Face.Regular, 13, textW - lw2), b.X + 8 + lw2, ty, Face.Regular, 13, t.Amber);
            }
            return clicked;
        }
    }

    /// A colony in the Load picker: its folder, its name (its newest save's), its saves newest
    /// first with why each wouldn't load (null: it would), and the rows' ids.
    internal sealed class LoadColony
    {
        public required string Folder, Name, Id;
        public required List<SaveInfo> Saves;
        public required string?[] Why;
        public required string[] SaveIds;
        /// One of its saves loads.
        public bool Loads => Array.IndexOf(Why, null) >= 0;

        /// The first save from `from` on (by `step`) the game would load, or -1.
        public int Loadable(int from, int step)
        {
            for (int i = from; i >= 0 && i < Saves.Count; i += step)
                if (Why[i] == null) return i;
            return -1;
        }
    }

    /// The Load picker's colonies, made once from the saves read (SaveFiles.Colonies), and each
    /// row's colony and save by its id (the keyboard's).
    internal sealed class LoadList
    {
        public readonly List<SaveInfo> Source;
        public readonly List<LoadColony> Colonies = new();
        public readonly Dictionary<string, (LoadColony C, int Save)> Rows = new();

        public LoadList(List<SaveInfo> all, HashSet<string> activeDlc, uint gameBuild)
        {
            Source = all;
            foreach (var (folder, list) in SaveFiles.Colonies(all))
            {
                var s = list[0];
                var c = new LoadColony
                {
                    Folder = folder,
                    Name = s.Colony.Length > 0 ? s.Colony : Path.GetFileNameWithoutExtension(s.Path),
                    Id = "colony:" + folder,
                    Saves = list,
                    Why = list.Select(x => SaveFiles.CantLoad(x, activeDlc, gameBuild)).ToArray(),
                    SaveIds = list.Select(x => "save:" + x.Path).ToArray(),
                };
                Colonies.Add(c);
                Rows[c.Id] = (c, -1);
                for (int i = 0; i < list.Count; i++) Rows[c.SaveIds[i]] = (c, i);
            }
        }
    }
}
