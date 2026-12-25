#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using OniMoono.Host.GameTweaks;

namespace OniMoono.Host.Launcher
{
    /// The sidebar's search over the whole launcher (docs/LAUNCHER.md, "Search"). While it has
    /// text the page is `search`: the pages and parts of them that match, the tweaks and options
    /// with their own controls, under their sections, and the mods. Emptied, the page before it.
    internal sealed unsafe partial class LauncherWindow
    {
        const string SearchField = "launcher-search";
        const int MostMods = 6;

        string search = "";
        /// Down (or Enter, `open`) pressed in the field: the first result gets the keyboard.
        bool toFirst, openFirst;
        /// The query whose words are marked in the rows drawn now, or null.
        string? marking;

        /// Another page: from its top, `focus` there scrolled to and given the keyboard.
        void Go(string to, string? focus = null)
        {
            (page, search) = (to, "");
            ui.ResetScroll("page");
            if (focus != null) ui.Wants = focus;
            ui.Animating = true;
        }

        /// The field in the sidebar at `y`; where it ends.
        float SearchBox(float y)
        {
            var b = new Box(12, y, SidebarWidth - 24, 34);
            bool typing = ui.Focus == SearchField && ui.Composition.Length == 0;
            toFirst = typing && page == "search" && ui.Key(Sdl.KeyDown);
            var before = search;
            ui.Field(SearchField, b, ref search, L("SEARCH"), out openFirst, search: true);
            // The shortcut, where it comes here (a page's own search goes first).
            if (search.Length == 0 && ui.Focus != SearchField && page != "mods")
            {
                string key = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
                if (g.Measure(L("SEARCH"), Face.Regular, 14).W + 34 + g.Measure(key, Face.Medium, 11).W + 60 < b.W)
                    KeyCap(KeyCap(b.Right - 8, b.Y + b.H / 2, "F") - 3, b.Y + b.H / 2, key);
            }
            if (search != before)
            {
                if (search.Trim().Length > 0) page = "search";
                else if (page == "search") LeaveSearch();
                if (page == "search") ui.ResetScroll("page");
            }
            return b.Bottom + 14;
        }

        /// A key's cap, its right edge at `right`; its left edge.
        float KeyCap(float right, float cy, string key)
        {
            var (w, h) = g.Measure(key, Face.Medium, 11);
            var cap = new Box(right - Math.Max(18, w + 10), cy - 9, Math.Max(18, w + 10), 18);
            g.Fill(cap, g.T.Selected, 5);
            ui.Quiet(true);
            g.Text(key, cap.X + (cap.W - w) / 2, cap.Y + (cap.H - h) / 2, Face.Medium, 11, g.T.Muted);
            ui.Quiet(false);
            return cap.X;
        }

        /// The search emptied: the page it began on, as it was, and no visit left of it.
        void LeaveSearch()
        {
            search = "";
            if (history.Drop() is { } to) Show(to);
            else page = "play";
            ui.Animating = true;
        }

        /// A page, or a part of one, by name. `In`: the page whose icon it has, named beside it
        /// (or `Beside`) unless it is that page. `Words`: what else finds it.
        record Found(string Id, string Title, string In, string Words, Action Open, string? Beside = null);

        IEnumerable<Found> Places()
        {
            string system = "group:" + GameTweakNames.OptionsSystem.Key;
            yield return new("play", L("PLAY"), "play", L("CONTINUE"), () => Go("play"));
            yield return new("load", L("LOAD_TITLE"), "play", "", () => { Go("play"); loadPicker = true; });
            yield return new("whats-new", L("WHATS_NEW"), "play", "", () => { Go("play"); OpenNotes(); });
            if (VersionsAvailable) yield return new("versions", L("VERSIONS"), "play", "", () => { Go("play"); OpenVersions(); });
            yield return new("mods", L("MODS"), "mods", "", () => Go("mods"));
            yield return new("add-mod", L("ADD_MOD"), "mods", "GitHub zip", () => { Go("mods"); addOpen = true; });
            if (Mods.Workshop) yield return new("updates", L("UPDATES"), "mods", string.Join('\n', ModeLabels()), () => Go("mods", "updates-mode/" + (int)Mods.Mode));
            yield return new("sandbox", L("SANDBOX"), "sandbox", L("SANDBOX_INTRO") + "\n" + string.Join('\n', Levels.Select(l => LevelName(l.Level))), () => Go("sandbox"));
            yield return new("allowed-urls", L("ALLOWED_URLS"), "sandbox", string.Join('\n', m.Allowed), () => Go("sandbox", "site"));
            yield return new("allowed-folders", L("ALLOWED_FOLDERS"), "sandbox", "", () => Go("sandbox", "folder"));
            foreach (var group in m.Groups)
                yield return new("group:" + group.Key, GroupTitle(group), "group:" + group.Key, group.Title, () => Go("group:" + group.Key));
            yield return new("mirror", L("DOWNLOAD_THROUGH"), system, L("DOWNLOAD_THROUGH_LINE"), () => Go(system, "mirror"));
            yield return new("data", L("DATA_FOLDER"), system, "", () => { Go(system); dataScrollTo = true; });
            foreach (var f in m.Folders)
                yield return new("folder-" + f.Id, f.Name, system, L("FOLDERS"), () => Go(system, "open:" + f.Id), L("FOLDERS"));
        }

        /// What finds a row besides its title: as in the game (MoonoTweaksMenu.Searchable), its
        /// line, tooltip, launch option, choices and name, and its English.
        static string WordsOf(TweakInfo row) => string.Join('\n', new[] { row.Id, row.Title, EffectOf(row), DetailOf(row), row.LaunchOption }
            .Concat(row.Choices?.Select(c => ChoiceLabel(row, c)) ?? []));

        void SearchPage(Box main)
        {
            var t = g.T;
            float x = main.X + 36, y = PageTop, w = Math.Min(760, main.W - 72);
            if (ui.Focus == null && ui.Key(Sdl.KeyEscape)) { LeaveSearch(); return; }
            var query = search.Trim();
            // The blocks: those with a title that matches first, else in the sidebar's order.
            var places = Places().Select(p => (Place: p, Rank: SearchMatch.Rank(query, p.Title, p.Words))).Where(p => p.Rank > 0).OrderByDescending(p => p.Rank).ToList();
            var mods = Mods.Rows.Select(r => (Row: r, Rank: SearchMatch.Rank(query, r.Name, r.Author?.Name ?? ""))).Where(r => r.Rank > 0).OrderByDescending(r => r.Rank).ToList();
            var blocks = new List<(int Rank, Func<float, float> Draw)>();
            if (places.Count > 0) blocks.Add((places[0].Rank, at => PlaceResults(x, at, w, places.ConvertAll(p => p.Place))));
            if (mods.Count > 0) blocks.Add((mods[0].Rank, at => ModResults(x, at, w, mods.ConvertAll(r => r.Row), query)));
            foreach (var group in m.Groups)
            {
                var rows = m.RowsOf(group).Select(r => (Row: r, Rank: SearchMatch.Rank(query, TitleOf(r), WordsOf(r)))).Where(r => r.Rank > 0).OrderByDescending(r => r.Rank).ToList();
                if (rows.Count > 0) blocks.Add((rows[0].Rank, at => TweakResults(x, at, w, group, rows.ConvertAll(r => r.Row))));
            }
            var heading = TweakUi("RESULTS_FOR", "Results for “{0}”").Replace("{0}", query, StringComparison.Ordinal);
            ui.CutText("sel:search-heading", heading, w, x, y, Face.SemiBold, 28, t.Text);
            ui.Mark("sel:search-heading", AxRole.Status, label: blocks.Count > 0 ? heading : L("SEARCH_NONE", query));
            y += 52;
            if (blocks.Count == 0)
            {
                ui.SelectableText("sel:search-none", L("SEARCH_NONE", query), x, y, Face.Regular, 14, t.Muted, w);
                return;
            }
            var view = new Box(main.X, y, main.W, height - y);
            float scroll = ui.Scroll("page", view, searchHeight);
            g.PushClip(view);
            marking = query;
            float ry = y - scroll;
            foreach (var (_, draw) in blocks.OrderByDescending(b => b.Rank)) ry = draw(ry) + 28;
            marking = null;
            toFirst = openFirst = false;
            g.PopClip();
            // Its height is known once drawn: again with the new one when it changed.
            float content = ry + scroll - y;
            if (Math.Abs(content - searchHeight) > 0.5f) (searchHeight, ui.Animating) = (content, true);
        }

        float searchHeight;

        /// The keyboard on the first result when the field asked: `id`, or with Enter `open`.
        void First(string id, Action? open = null)
        {
            if (!toFirst && !openFirst) return;
            bool opens = openFirst && open != null;
            toFirst = openFirst = false;
            if (opens) { open!(); return; }
            (ui.Wants, ui.KeyboardUsed) = (id, true);
        }

        float PlaceResults(float x, float y, float w, List<Found> places)
        {
            var t = g.T;
            const float h = 40;
            ui.SelectableText("sel:search-go-to", L("SEARCH_GO_TO"), x, y, Face.SemiBold, 16, t.Text);
            y += 30;
            First("go:" + places[0].Id, places[0].Open);
            ui.Group("search-places", AxRole.List, new Box(x, y, w, places.Count * h), L("SEARCH_GO_TO"));
            for (int i = 0; i < places.Count; i++, y += h)
            {
                var p = places[i];
                string id = "go:" + p.Id;
                // (Its hover reaches past the text, which lines up with the rows below.)
                var b = new Box(x - 10, y, w + 20, h);
                bool open = ui.Clicked(id, b, group: "search-places", radius: 8);
                var look = UiRules.LookFor(true, ui.Hot == id, ui.Held(id));
                if (look != UiRules.Look.Normal) g.Fill(b, look == UiRules.Look.Pressed ? t.Selected : t.Hover, 8);
                // (A tweaks' section has no icon of its own: System's.)
                if (!NavIcon(p.In, x, y + h / 2, t.Muted)) NavIcon("group:" + GameTweakNames.OptionsSystem.Key, x, y + h / 2, t.Muted);
                var place = p.Beside ?? (p.In == p.Id ? "" : PageTitle(p.In));
                float pw = place.Length > 0 ? g.Measure(place, Face.Regular, 13).W + 16 : 0, tx = x + 30;
                ui.Mark(id, AxRole.ListItem, label: p.Title, description: place.Length > 0 ? place : null, pos: i + 1, size: places.Count);
                var title = g.Fit(p.Title, Face.Medium, 15, w - 30 - pw);
                float ty = y + (h - g.LineHeight(Face.Medium, 15)) / 2;
                MarkWords(title, tx, ty, Face.Medium, 15, w);
                g.Text(title, tx, ty, Face.Medium, 15, t.Text);
                if (pw > 0) g.Text(place, x + w - pw + 16, y + (h - g.LineHeight(Face.Regular, 13)) / 2, Face.Regular, 13, t.Muted);
                if (open) p.Open();
            }
            ui.EndGroup();
            return y;
        }

        string PageTitle(string id) => id switch
        {
            "play" => L("PLAY"),
            "mods" => L("MODS"),
            "sandbox" => L("SANDBOX"),
            _ => GroupTitle(GameTweakNames.Groups.First(gr => "group:" + gr.Key == id)),
        };

        float ModResults(float x, float y, float w, List<ModRow> rows, string query)
        {
            const float h = 56;
            if (ui.Link("search-mods", x, y, L("MODS"), 16, g.T.Text, Face.SemiBold)) ShowMods(query);
            y += 30;
            First("mod:" + rows[0].Entry.Key, () => OpenMod(rows[0]));
            int shown = Math.Min(rows.Count, MostMods);
            ui.Group("search-mods-list", AxRole.List, new Box(x, y, w, shown * h), L("MODS"));
            for (int i = 0; i < shown; i++, y += h) ModRowView(new Box(x - 4, y, w + 8, h), rows[i], i + 1, shown);
            ui.EndGroup();
            if (rows.Count > shown)
            {
                if (ui.Link("search-all-mods", x, y + 8, L("SEARCH_SHOW_ALL", rows.Count), 13)) ShowMods(query);
                y += 30;
            }
            return y;
        }

        /// The Mods page with the same search.
        void ShowMods(string query)
        {
            Go("mods");
            (addOpen, modFilter, modSearch) = (false, "all", query);
            ui.ResetScroll("mods");
        }

        /// A mod found, on the Mods page: chosen, its row in view.
        void OpenMod(ModRow row)
        {
            Go("mods");
            (addOpen, modFilter, modSearch, selectedMod) = (false, "all", "", row.Entry.Key);
            // (A row out of view is drawn for the keyboard once it has it.)
            ui.RevealFocus("mod:" + row.Entry.Key);
        }

        float TweakResults(float x, float y, float w, TweakGroup group, List<TweakInfo> rows)
        {
            if (ui.Link("search-group:" + group.Key, x, y, GroupTitle(group), 16, g.T.Text, Face.SemiBold)) Go("group:" + group.Key);
            y += 24;
            if (rows.Find(r => !m.State(r).Locked) is { } first)
                First(first.Choices != null ? $"choice:{first.Id}/{m.State(first).Value}" : "switch:" + first.Id);
            foreach (var row in rows)
            {
                float h = RowHeight(row, TextWidth(row, w));
                Row(new Box(x, y, w, h), row);
                y += h;
            }
            return y;
        }

        /// A highlighter's yellow, over either theme.
        static readonly Rgba highlighter = Rgba.Hex(0xf5c542, 0.3f);

        /// The search's words marked behind a line of text about to be drawn there. (Not on one
        /// that wraps.)
        void MarkWords(string text, float x, float y, Face face, float size, float wrap)
        {
            if (marking == null || g.Measure(text, face, size).W > wrap) return;
            float h = g.LineHeight(face, size);
            foreach (var (from, to) in SearchMatch.Marks(marking, text))
            {
                float a = g.Advance(text, from, face, size), z = g.Advance(text, to, face, size);
                g.Fill(new Box(x + a - 1, y, z - a + 2, h), g.T.HighContrast ? g.T.Ring.With(0.3f) : highlighter, 3);
            }
        }
    }
}
